# Transactional Outbox와 Worker 설계

**도메인이 실제 변경을 기록하고, Repository가 저장할 변경과 함께 이벤트를 수집하며, UnitOfWork가 두 데이터를 같은 PostgreSQL 트랜잭션에 저장한다.** 일반적인 유즈케이스는 도메인 행위와 기존 저장 포트만 호출한다. 상태 변화 없이 다시 전달해야 하는 작업에만 공통 수집 포트 하나를 사용한다.

이 문서는 CloudSharp Production v1의 P1-07 구현 기준이다. 2026-12-16에 결정한 공용 Stream 방식(A), 그룹별 독립 처리, 인프라 자동 복구와 첫 처리 실패의 즉시 DLQ(Dead Letter Queue) 격리를 포함한다. **P1-07은 1~7단계까지 완료했다.** 8단계 수동 재시도와 운영·배포 작업은 [Outbox 후속 백로그](../decisions/outbox-backlog.md)에서 관리한다.

## 범위와 현재 상태

| 구분 | 현재 저장소 | 목표 |
|---|---|---|
| 이벤트 발생 | Space·멤버십·초대·Mount·파일·폴더·태그·공유 링크·휴지통·파일 분석의 도메인 행위가 `Raise`를 호출한다. | [저장소별 수집 경로](#저장소별-수집-경로)를 유지하고 새 행위도 같은 방식으로 연결한다. |
| 적재 | EF 저장소와 조건부 Dapper 쓰기가 [수집기](../../src/CloudSharp.Infrastructure/Persistence/Transactions/DomainEventCollector.cs)를 공유한다. `SaveChangesAsync`가 같은 트랜잭션에서 업무 변경과 `outbox_events`를 저장한다. | 새 쓰기 경로에도 동일한 수집 절차를 적용한다. |
| 전달 | [Worker 프로세스](../../src/CloudSharp.Api/Workers/README.md) 하나에서 [Relay](../../src/CloudSharp.Infrastructure/Messaging/OutboxRelay/README.md)가 공용 Redis Stream에 발행하고 알림 소비자가 읽는다. API 프로세스는 Realtime을 위해 독립적으로 읽는다. | [휴지통·분석 처리기에 실제 어댑터를 등록](consumer-group-execution.md#활성화-조건)해 같은 Worker에서 나머지 네 그룹을 가동한다. |
| 복구 | 일시 장애는 자동 복구하고 처리 실패는 해당 그룹만 DLQ에 격리한다. TR-08·FA-03은 해당 그룹이 활성화되면 시작한다. 전달 유실이 의심되면 원본을 보존하고 경보를 남긴다. | 운영 대시보드와 경보 수신을 검증하고 격리된 실패의 조회와 수동 재시도를 제공한다. |

[전체 흐름](#전체-흐름) · [적재 방식](#이벤트-수집과-적재) · [트랜잭션 수명](#저장과-트랜잭션-수명) · [장애별 동작](#장애별-동작) · [저장소별 수집 경로](#저장소별-수집-경로) · [단계별 검증](#구현-순서와-검증-기준)

관련 문서에는 [도메인별 이벤트 정의](../events/README.md), [소비자 그룹](../events/consumer-groups.md), [이벤트 목록과 메시지 계약](../../contracts/events/README.md)과 [저장소 공통 계약](../repositories/persistence-repositories.md)이 있다.

## 전체 흐름

```mermaid
flowchart TD
    U["유즈케이스"] --> D["도메인 행위와 이벤트 기록"]
    D --> W["Repository가 변경 등록"]
    W --> C["시도별 이벤트 수집"]
    X["상태 변경 없는 재전달 요청"] --> C
    C --> M["EventCatalog.Map"]
    M --> I["InternalOnly 발행 제외"]
    W --> S["UnitOfWork 저장"]
    M -->|공개 계약| S
    S --> P["PostgreSQL 커밋<br/>업무 데이터와 Outbox"]
    P --> R["Relay 선점 및 발행"]
    R --> E["공용 Redis Stream"]
    E --> G["file-analysis · trash · notification<br/>그룹별 독립 처리"]
    E -->|XREAD| RT["API Realtime · 권한 확인"]
    RT -->|화면 갱신| SSE["세션별 SSE"]
    G --> OK["그룹별 성공 기록 후 ACK"]
    G -->|notification| N["PostgreSQL 알림 저장"]
    N -->|API가 사용자별 커서 이후 조회| SSE
    G --> F["해당 그룹의 처리 실패 확정"]
    F --> Q["DLQ 저장과 격리 완료 기록"]
    Q --> ACK["실패한 그룹만 ACK"]
    Q -.-> OP["후속 기능에서 해당 그룹만 수동 재시도"]
```

`FileCreated`는 `file-analysis` 그룹이 FA-01을 실행하고 API가 `contents.changed`를 보낸다. 개인 알림은 저장하지 않는다. `FileMalwareDetected`는 `notification` 그룹의 알림 저장과 API의 `file.scan.changed` 두 경로로 전달한다. 한쪽의 실패가 다른 쪽을 다시 실행시키지 않는다. 그룹과 조건은 [소비자 그룹](../events/consumer-groups.md)에 있다. 감사는 업무 트랜잭션에서 직접 저장한다. [감사 계약](../decisions/api-admin-bypass-audit.md)

## 계층별 책임

| 위치 | 구성 요소 | 책임 |
|---|---|---|
| Core / Domain | `IDomainEvent`, `DomainEvent`, `AggregateRoot`, `DomainEvent`를 상속한 업무별 sealed record | 변경이 실제로 일어났는지 판단하고 그 순간의 값을 기록한다. `DomainEvent`가 EventId를 발급한다. |
| Core / UseCases | 기존 유즈케이스, 예외적으로 `IEventCollector` | 트랜잭션 범위와 저장 시점, 분석 예약 시각, 상태 변경 없는 재전달 여부를 결정한다. |
| Infrastructure / Persistence | Repository 공통 저장 헬퍼, `DomainEventCollector` | 저장에 수락된 변경의 이벤트만 현재 트랜잭션 시도에 수집한다. |
| Core / Messaging, Infrastructure / Persistence / Outbox | `EventCatalog.Map`, 직렬화기, `OutboxEventEntity` | 공개 계약과 버전을 적용하고 허용된 필드만 저장한다. |
| Infrastructure / Persistence / Transactions | `EfCoreUnitOfWork`, `EfCoreTransactionExecutor` | 저장 배치, 커밋·롤백, 실행 시도별 상태 정리를 맡는다. |
| Core / Domain·Workers·UseCases | `WorkerJobExecution`, WK-01 파이프라인, WK-02~04와 `IJobExecutionRepository` | 중복 판정, 실행 이력 상태 전이, 업무 호출과 트랜잭션 순서를 결정한다. |
| Infrastructure / Persistence·Messaging | `JobExecutionRepository`, Relay와 Redis 어댑터 | 조건부 SQL과 잠금, 발행·수신·ACK, heartbeat 타이머와 DLQ 전송을 구현한다. |
| API / Workers | Worker 실행 모드와 DI | 배치 소비를 요청하고 종료 신호를 전달한다. |
| API / Realtime | SSE 엔드포인트와 연결 관리 | API 실행 모드에서 사용자별 연결을 관리하고 클라이언트에 이벤트를 전송한다. |

이름은 목표 설계 기준이다. Core 도메인은 EF, Redis, Outbox 테이블, JSON 스키마에 의존하지 않는다. 업무별 이벤트가 늘어날 때 추가하는 항목은 도메인 이벤트 타입, 외부 매핑과 검증 사례다. 저장 포트에 이벤트별 메서드를 추가하지 않는다.

## 도메인 이벤트의 발생

`IDomainEvent`는 `EventId`와 UTC `OccurredAt`을 가진다. 업무별 이벤트는 기반 record인 [DomainEvent](../../src/CloudSharp.Core/Domain/Common/Event/DomainEvent.cs)를 상속한 sealed record로 작성한다. `DomainEvent`는 생성할 때 발생 시각으로 UUIDv7 EventId를 한 번 발급하고 UTC가 아닌 시각을 거부한다. 업무 시각은 해당 행위에 전달한 `now`를 사용한다.

[AggregateRoot](../../src/CloudSharp.Core/Domain/Common/Event/AggregateRoot.cs)는 이벤트를 발생 순서대로 보관하고 읽기 전용 `DomainEvents` 목록과 `protected void Raise(IDomainEvent domainEvent)`를 제공한다. 이벤트를 발생시키는 도메인에만 적용한다. `DomainEvents`는 읽은 시점의 복사본이다. 커밋이 확인되면 TransactionExecutor가 `RemoveDomainEvents`로 이번에 반영한 이벤트만 지운다. 이 메서드는 EventId로 비교하고 목록에 없는 이벤트는 무시한다. Infrastructure에서 호출하므로 public이지만 도메인과 유즈케이스는 호출하지 않는다.

- 새 Aggregate 생성과 실제 상태 전이가 성공한 뒤에만 기록한다. 유효성 검사 실패, 같은 값으로 변경, 멱등 성공, `Reconstitute`와 조회에서는 기록하지 않는다.
- 이벤트는 PublicId, 변경 후 버전, 발생 시각, 사유 코드처럼 발생 당시 필요한 값을 복사한다. 가변 Aggregate 참조나 최종 저장 시 다시 조회한 상태를 본문으로 사용하지 않는다. 버전이 없는 `FileAnalysis`·`TrashOperation`은 버전을 담지 않는다. 도메인별 필드와 기록 조건은 [도메인 이벤트](../events/README.md)에 있다.
- 하나의 변경을 여러 객체가 함께 처리할 때 이벤트를 남기는 주체를 한 곳으로 정한다. `File`과 `Folder`는 내부 `DirectoryEntry`가 보고한 변경을 자신의 공개 이벤트로 남긴다. 태그 병합은 `Tag.MergeInto`에서만 기록해 공통 삭제 로직을 거치더라도 `TagDeleted`가 생기지 않는다.
- 같은 대상과 같은 이벤트 종류여도 서로 다른 변경에는 다른 EventId를 부여한다. 한 번의 파일 변경에서 이름과 부모가 모두 바뀌면 `FileRenamed`와 `FileMoved`가 하나씩 생긴다. 새 발생은 생성자로 만든다. `with` 식은 EventId를 그대로 복사하므로 새 발생을 만들 때 쓰지 않는다.
- 변경이 발생한 뒤 저장 포트에 전달되지 않은 객체의 이벤트는 Outbox에 들어가지 않는다. 저장 직후 객체를 다시 바꾸면 변경 등록도 다시 해야 한다.

### 공유 링크 폐기 예시

[ShareLink](../../src/CloudSharp.Core/Domain/ShareLinks/ShareLink.cs)는 링크를 생성하거나 복원할 때 Space와 Mount의 공개 ID를 받는다. 위치가 비어 있으면 수집기가 저장 전에 공개 ID를 조회한다.

```csharp
public interface IDomainEvent
{
    Guid EventId { get; }
    DateTimeOffset OccurredAt { get; }
}

public abstract record DomainEvent : IDomainEvent
{
    protected DomainEvent(DateTimeOffset occurredAt)
    {
        if (occurredAt.Offset != TimeSpan.Zero)
            throw new ArgumentException("Domain event occurrence time must be UTC.", nameof(occurredAt));

        EventId = Guid.CreateVersion7(occurredAt);
        OccurredAt = occurredAt;
    }

    public Guid EventId { get; }
    public DateTimeOffset OccurredAt { get; }
}

public enum ShareLinkRevocationReason { Direct = 1, TargetPurged }

public sealed record ShareLinkRevoked(
    Guid ShareLinkPublicId, long Version, Guid SpacePublicId, Guid MountPublicId,
    ShareLinkRevocationReason Reason, DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);
```

도메인은 실제로 폐기한 링크에만 이벤트를 남긴다. 이미 끝난 링크는 버전과 이벤트가 그대로다.

```csharp
// ShareLink.Revoke 내부
if (GetTerminalError(now) is not null)
    return Result.Ok();

return ApplyChange(now, () =>
{
    Status = ShareLinkStatus.Revoked;
    RevokedAt = now;
}, () => new ShareLinkRevoked(
    PublicId, Version, Location.SpacePublicId, Location.MountPublicId, reason, now));
```

다음은 저장 흐름만 보인 예다. 기존 접근 범위 검사, 이미 종료된 링크에 대한 성공 응답, 기대 버전 검사와 결과 DTO 변환은 유지한다.

```csharp
var observedVersion = link.Version;
var changed = link.Revoke(now, reason);
if (changed.IsFailed)
    return changed;
if (link.Version == observedVersion)
    return Result.Ok();

var staged = await writer.UpdateAsync(link, observedVersion, ct);
if (staged.IsFailed)
    return staged;

var saved = await unitOfWork.SaveChangesAsync(ct);
return saved.IsSuccess ? Result.Ok() : Result.Fail(saved.Errors);
```

매퍼는 `Direct`를 `DIRECT`, `TargetPurged`를 `TARGET_PURGED`로 변환한다. 영구 삭제도 같은 도메인 행위를 거친다. 링크 토큰, 비밀번호, 해시와 운영자가 입력한 자유 형식 사유는 이벤트에 싣지 않는다.

## 이벤트 수집과 적재

### 저장할 변경에서 수집

[TagWriter](../../src/CloudSharp.Infrastructure/Persistence/Repositories/Tags/TagWriter.cs)는 `Tag`를 `TagEntity`로 변환한다. [FileTagWriter](../../src/CloudSharp.Infrastructure/Persistence/Repositories/Tags/FileTagWriter.cs)의 일부 집합 변경은 SQL로 직접 수행한다. EF ChangeTracker만 순회하면 원본 도메인 이벤트와 직접 실행한 명령을 모두 확인할 수 없다.

EF Writer는 변경을 수락한 직후 `dbContext.Events.Capture(aggregate)`를 호출한다. 이때 복사한 목록만 이번 저장에 포함한다. `DapperDbSession.ExecuteMutationAsync`는 현재 트랜잭션에 SQL을 결합하고 영향받은 행이 있을 때만 같은 수집기를 호출한다. 태그 병합처럼 연결 행만 일괄 갱신하는 SQL은 별도 파일 이벤트를 만들지 않는다.

행위가 알고 있는 공개 ID를 우선 사용한다. 기존 호출에 숫자 FK만 있는 멤버십 대상자·초대자·업로더 등은 변경 등록 때 키를 복사한다. [OutboxReferences](../../src/CloudSharp.Infrastructure/Persistence/Transactions/OutboxReferences.cs)가 같은 DbContext에서 누락된 공개 ID를 확인한다. 공개 메시지에는 숫자 키가 들어가지 않는다. `aggregate_id`와 `space_id`는 등록 시 확인한 양수만 내부 열에 기록한다. `actor_user_id`는 대상자와 구분하기 위해 비워 둔다.

조건부 갱신이 거절된 객체는 폐기한다. 같은 객체를 수정해 다시 제출하면 거절된 변경의 이벤트까지 섞일 수 있다. 재시도에는 최신 상태를 읽어 다시 적용한다.

| 경로 | 수집 시점과 조건 |
|---|---|
| EF 추가·수정 | Entity 매핑과 변경 등록, 관찰한 버전 설정이 끝난 뒤 수집한다. 저장 시 동시성 검사가 실패하면 전체를 롤백한다. |
| 조건부 Dapper 쓰기 | 같은 `DapperDbSession`에서 조건을 만족한 행만 수집한다. 영향 행이 0이거나 `TryUpdateAsync`가 `false`이면 해당 변경의 이벤트도 0건이다. |
| 집합 변경 | 도메인의 업무 단위를 따른다. 태그 병합은 `TagsMerged` 한 건을 기록한다. 대상 영구 삭제로 공유 링크를 폐기하면 실제로 전이한 링크마다 한 건을 기록한다. |
| 이벤트만 등록 | 아래 공통 포트로 현재 시도에 등록한 후 같은 `SaveChangesAsync`를 거친다. EF 업무 행 변경이 없어도 이벤트를 저장한다. |

### 스냅샷과 예약 작업

- **휴지통**의 [쓰기 포트](../../src/CloudSharp.Core/Abstractions/Persistence/Trash/ITrashOperationWriter.cs)는 생성과 갱신 시 `TrashOperation`을 받는다. `AddAsync`가 반환한 내부 ID로 대상 항목을 같은 트랜잭션에서 연결한다. `TryUpdateAsync`는 `TrashOperationSnapshot`에 있는 상태·시도 횟수·Worker·lease·진행 위치 등을 조건으로 갱신한다. 다른 작업자가 먼저 변경하면 `false`를 반환하고 해당 이벤트를 수집하지 않는다.
- **파일 분석**은 실행을 만들 때 `FileAnalysisPlanned`를 한 번 기록한다. 즉시 실행은 `now`, 지연 실행은 호출자가 정책으로 계산한 UTC 시각을 생성·예약 행위에 전달한다. `ScheduleRetry(now, availableAt)` 내부에서 공용 생성 함수를 호출해도 계획은 한 건이다. 발생 시각과 전달 가능 시각은 분리해 후자를 `available_at`에 매핑한다.
- **자동 태그**는 [ApplyAutoTagsStep](../../src/CloudSharp.Core/UseCases/FileAnalyses/MetadataCompletions/ApplyAutoTagsStep.cs)에서 새 Tag의 내부 ID를 얻기 위해 중간 저장을 한다. 이때 `TagCreated`를 저장하고, 파일 연결이 실제로 바뀐 다음 저장에서 `FileTagsChanged`를 추가한다. 이후 분석 결과 저장에 실패하면 앞의 두 기록도 취소한다.

### 상태 변경 없는 재전달

일반적인 생성·변경은 도메인 이벤트로 처리한다. 대기 중인 휴지통 작업을 깨우거나 전달이 누락된 분석 실행을 다시 요청할 때는 새 상태 전이가 없을 수 있다. 이 경우에만 Core의 공통 `IEventCollector.Add(IDomainEvent)`를 쓴다. 이 메서드는 동기적으로 현재 수집기에 추가하며 I/O를 수행하지 않는다.

| 상황 | 이벤트를 만드는 곳 |
|---|---|
| 휴지통 최초 요청, `Retry`, `Restart` | `TrashOperation`의 성공한 상태 전이 |
| 선행 작업 완료 후 대기 작업 깨우기, TR-08의 순수 재전달 | 복구 흐름이 대상별로 공통 수집기에 `TrashOperationRequested` 등록 |
| 새 분석 실행, 자동·수동 재분석 | 새 `FileAnalysis`의 생성·예약 행위 |
| FA-03이 기존 실행의 전달 누락을 확인 | 공통 수집기에 기존 실행 PublicId로 `FileAnalysisPlanned` 등록 |

같은 원본의 전송 복구는 기존 EventId를 유지한다. 업무에서 별도의 전달 요청을 만들 때만 새 EventId를 부여한다. 같은 요청을 도메인과 공통 포트 양쪽에서 동시에 기록하지 않는다. [격리 우회 방지 규칙](#업무-재시도와의-경계)도 함께 적용한다.

## 저장과 트랜잭션 수명

`DomainEventCollector` 하나를 동일 DbContext의 Writer, 예외 경로의 `IEventCollector`, UnitOfWork와 TransactionExecutor가 공유한다. DI 수명은 scoped로 두고 실제 목록은 **트랜잭션 실행 시도마다** 새로 연다. 한 요청이나 Worker scope에서 트랜잭션이 여러 번 열려도 서로 섞이지 않는다.

1. [TransactionExecutor](../../src/CloudSharp.Infrastructure/Persistence/Transactions/EfCoreTransactionExecutor.cs)가 실행 전략의 콜백 안에서 수집 범위와 DB 트랜잭션을 연다. 두 오버로드와 API 멱등 처리 경로가 같은 규칙을 따른다. 기존 EF 호출이 실행 직전에 등록한 변경은 첫 시도에 포함되므로 재실행 가능한 업무는 콜백 안에서 변경을 다시 등록한다. 상태 전이 없는 `IEventCollector.Add`는 실행 중인 트랜잭션 시도에서만 허용한다.
2. 수집기는 EventId로 중복을 확인한다. 같은 불변 이벤트를 여러 번 등록해도 한 번만 저장한다. 동일 ID에 서로 다른 내용이 들어오면 실패한다. 수집 순서와 이벤트를 소유한 객체를 함께 기억한다.
3. [UnitOfWork](../../src/CloudSharp.Infrastructure/Persistence/Transactions/EfCoreUnitOfWork.cs)가 이번 시도에 아직 저장하지 않은 이벤트만 가져온다. 매핑과 스키마 검증을 마치고 `PENDING` 행을 같은 DbContext에 추가한 다음 기존 `TrySaveChangesAsync`를 호출한다. 기존 저장 오류 변환을 유지한다.
4. 저장 성공 시 해당 배치의 ID만 저장 완료로 표시한다. 이 표시는 현재 시도 안에서만 유효하다. 이후 같은 이벤트는 건너뛰고 새 이벤트만 저장한다. 아직 Aggregate의 이벤트를 지우거나 Redis를 호출하지 않는다.
5. 변환·저장 실패, 실패 Result, 예외 또는 취소 시 해당 시도를 롤백한다. 저장 실패를 무시하거나 수집한 이벤트를 저장하지 않은 채 콜백이 성공해도 커밋을 거부한다. Executor가 임의로 마지막 저장을 대신하지 않는다.
6. 업무 저장과 필요한 멱등 완료 기록을 마친 뒤 커밋한다. 커밋 성공이 확인되면 원본 객체에서 이번에 반영한 이벤트만 제거한다. `finally`에서 시도별 수집 상태와 EF 추적 상태를 정리한다. 롤백한 객체를 다음 요청에 공유하지 않는다.

`SaveChangesAsync`의 반환값은 저장한 EF 항목 수이므로 Outbox 행도 포함할 수 있다. 조건부 변경의 성공 여부와 업무 건수는 Writer의 결과로 판단한다.

| 중단 시점 | 복구 기준 |
|---|---|
| 커밋 전 롤백이 확인됨 | 이전 시도의 배치와 저장 완료 표시를 폐기한다. 다시 실행할 때 DB에서 업무 상태를 읽어 변경을 재구성한다. 콜백 밖에서 생성해 다시 넘긴 객체도 Writer 등록 시 새 범위에서 다시 수집한다. |
| 커밋 응답만 유실됨 | API 멱등 완료 기록, 업무 고유 키 또는 기존 EventId로 결과를 먼저 확인한다. 결과가 불명확한 채 새 ID로 같은 명령을 실행하지 않는다. |
| 커밋 후 Relay 시작 전 종료 | PostgreSQL의 `PENDING` 행이 남는다. 다른 Relay가 이어서 발행한다. |

### 두 번 저장하는 예

메타데이터 분석에서 새 자동 태그 하나를 연결한 뒤 분석을 완료한다고 하자. 이 예에서는 추가 썸네일 작업을 예약하지 않는다.

| 순서 | 이번 저장에서 추가되는 이벤트 | 커밋 전 같은 트랜잭션에 보이는 행 |
|---|---|---|
| Tag 생성 후 첫 저장 | `TagCreated` | 1건 |
| 파일 태그 연결과 분석 완료 후 두 번째 저장 | `FileTagsChanged`, `FileAnalysisCompleted` | 3건 |
| 추가 변경 없이 다시 저장 | 없음 | 3건 |

커밋하면 세 건 모두 발행 대상이다. 첫 저장 이후 어느 시점에서든 롤백하면 업무 변경과 이벤트 모두 남지 않는다.

## 외부 이벤트로 변환

[EventCatalog.Map](../../src/CloudSharp.Core/Messaging/EventCatalog.cs)이 도메인 타입별로 [공개 이벤트 계약](../../contracts/events/README.md#이벤트-목록)을 선택한다. 등록된 외부 이벤트는 한 발생당 한 행을 만든다. 소비자가 없는 타입은 `[InternalOnly]`를 붙이고 적재 대상에서 제외한다. 미등록 타입, 특성과 공개 매핑의 중복, 소비자가 없는 공개 매핑, 유효하지 않은 payload는 오류다. 클래스 이름을 추론하거나 도메인 객체를 그대로 직렬화하지 않는다.

화면 갱신과 알림에 필요한 Space·Mount·File·수신자의 PublicId를 이벤트에 담는다. Aggregate가 내부 ID만 가지고 있으면 업무를 수행하며 읽은 대상의 PublicId를 행위에 전달한다. 삭제 후에 대상 ID를 복원하거나 알림·SSE 전용 발행 메서드를 포트에 추가하지 않는다.

| 저장 값 | 출처와 규칙 |
|---|---|
| `event_id`, `occurred_at` | 도메인이 기록한 발생 ID와 UTC 시각을 유지한다. |
| `event_type`, `event_version` | 명시한 계약 이름과 스키마 버전이다. Aggregate 상태 버전과 구분한다. |
| `aggregate_type`, `aggregate_public_id` | 대상 종류와 공개 ID를 쓴다. 신규 객체의 DB 내부 ID를 얻으려고 추가 저장하지 않는다. |
| `aggregate_id`, `space_id`, `actor_user_id` | v1에서는 비워 둔다. 도메인 이벤트가 내부 숫자 ID를 담지 않기 때문이다. 내부 추적이 필요해지면 이벤트 필드와 함께 정한다. |
| `payload_json`, `headers_json` | 허용한 payload와 추적 정보만 포함한다. 외부에 내부 숫자 ID, 토큰, 해시, 비밀번호, 파일 경로나 본문을 노출하지 않는다. |
| `status`, `attempts`, `available_at`, `created_at` | 최초 상태는 `PENDING`, 발행 시도는 0이다. 예약이 없으면 발생 시각부터 발행할 수 있다. 생성 시각은 실제 적재 시각이다. |

## 전달 흐름

1. [Relay](../../src/CloudSharp.Infrastructure/Messaging/OutboxRelay/PostgresOutboxRelay.cs)가 발행 시각이 지난 `PENDING` 행과 점유가 만료된 `PROCESSING` 행을 `(available_at, id)` 순서로 최대 32건 선택한다. `FOR UPDATE SKIP LOCKED`와 `UPDATE … RETURNING`을 한 SQL 문으로 실행한다. 매 선점마다 새로운 토큰과 DB 시각 기준 30초의 만료 시각을 쓴다.
2. 선점을 커밋한 뒤 DB 트랜잭션 밖에서 공용 Redis Stream에 `XADD`한다. 이벤트당 논리적 발행은 하나이고 별도 `outbox_deliveries` 테이블은 두지 않는다. 응답이 유실되면 물리적으로 중복 발행될 수 있다.
3. 선점 당시 소유자와 만료 시각이 일치하고 선점이 여전히 유효할 때만 메시지 ID와 `PUBLISHED`를 기록한다. 발행 실패도 소유권을 검사해 반영한다. 만료 복구는 관찰한 선점이 그대로이고 기간이 지난 경우에만 수행한다. 이미 선점을 잃은 Relay는 새 소유자의 결과를 변경할 수 없다.
4. 각 그룹은 공용 Stream을 독립적으로 읽는다. 카탈로그에서 담당 범위 밖으로 확인한 이벤트는 바로 ACK한다. [카탈로그에 없는 종류](consumer-group-execution.md#카탈로그에-없는-이벤트)는 해당 메시지의 ACK만 보류하고 경보한다. 담당 이벤트의 미지원 버전이나 누락된 처리기는 실패로 격리한다. `PUBLISHED`는 Redis가 발행을 수락했다는 뜻이며 그룹별 완료 여부는 실행 이력에 기록한다.

## SSE 전달 책임

현재는 단일 API 인스턴스가 `GET /api/v2/events/stream` 연결을 메모리에서 관리하고 각 클라이언트에 직접 전송한다. SSE 전용 서버나 별도 Redis Pub/Sub 중계는 두지 않는다. 업무 유즈케이스는 SSE 연결이나 전송 결과에 의존하지 않는다.

- **화면 갱신**은 API 프로세스의 [Realtime 소비자](../events/consumer-groups.md#realtime-소비자)가 공용 Stream을 그룹 없이 `XREAD`로 읽는다. 파일·폴더·휴지통·분석·검사·태그·공유 링크·Mount·Space 접근 변경 신호를 보낸다. 전송 전 권한을 확인하고 `id`는 붙이지 않는다. API 재시작 시 클라이언트는 재연결해 화면을 다시 조회한다.
- **Redis만 단절**되면 현재 위치를 유지해 연결 복구 후 마지막 Stream ID 다음부터 읽는다. 기준점 유실 시 현재 끝으로 이동해 `realtime.reset`으로 재조회를 요청한다. 영속 알림의 `Last-Event-ID`는 유지한다. 화면 갱신에는 실행 이력·ACK·DLQ가 없다.
- **영속 알림**은 `notification` 그룹이 PostgreSQL에 저장한다. API는 연결된 사용자의 알림을 짧은 주기(기본 2초)로 각 연결의 cursor 이후부터 조회해 보낸다. 재연결 시 `Last-Event-ID` 이후를 보충하는 조회와 같다. 지연을 줄여야 하면 PostgreSQL `LISTEN/NOTIFY`로 같은 조회를 바로 깨운다. SSE 전송 실패로 완료된 알림 저장 작업을 다시 실행하지 않는다.

## 식별자와 저장 경계

| 값 | 발급·보존 규칙 |
|---|---|
| `EventId` | 도메인 이벤트 또는 새 전달 요청을 만들 때 UUIDv7을 한 번 발급한다. 재발행해도 유지한다. |
| `StreamMessageId` | 실제 `XADD`마다 Redis가 발급한다. 동일한 이벤트에 여러 메시지 ID가 생길 수 있다. |
| `ConsumerGroup` | 업무 처리기별로 고정한 논리 이름이다. 프로세스나 인스턴스가 교체돼도 유지한다. |
| `JobId` | 그룹이 담당 이벤트를 처음 처리할 때 UUIDv7으로 발급해 실행 이력에 저장한다. 중복 수신, 인프라 복구, 후속 수동 재시도에 같은 값을 사용한다. |
| `FailureId` | 확정된 실패 한 건을 식별한다. 같은 실패를 DLQ에 다시 기록할 때 유지하고, 수동 재시도가 다시 실패하면 새로 발급한다. |

- `outbox_events`에는 이벤트별로 한 행을 둔다. 발행 상태는 `PENDING → PROCESSING → PUBLISHED`다. Redis 일시 장애 시 `PENDING`으로 돌아간다. 점유가 만료된 행은 다음 선점에서 새 토큰으로 인계한다. 발행 자체가 영구적으로 불가능한 손상 데이터만 `DEAD`로 격리하고 경보를 보낸다. 소비자의 실패는 이미 발행한 행을 변경하지 않는다.
- `worker_job_executions`는 `UNIQUE (source_event_id, consumer_group)`과 `UNIQUE (job_id)`를 둔다. 한 그룹은 이벤트당 논리 작업 하나를 맡는다. 여러 Worker가 같은 작업을 받으면 최초 등록에 성공한 하나만 실행한다. 점유 만료 후 인계받은 Worker는 회차를 올린다. 결과를 저장할 때 현재 회차와 일치하는지 확인해 이전 소유자의 늦은 결과를 차단한다.
- 짧은 DB 작업은 업무 반영과 실행 성공을 같은 트랜잭션으로 확정한다. 여러 트랜잭션이나 외부 I/O가 필요한 작업은 업무 상태와 고유 키로 중단 지점에서 이어간다. 결과 저장 뒤 실행 이력 갱신 전에 종료돼도 기존 결과를 확인하고 중복 반영을 막는다.
- [메시지 계약](../../contracts/events/README.md)에 따라 외부 식별자를 사용한다. 재전달로 순서가 바뀔 수 있으므로 상태 변경은 대상의 현재 상태와 버전을 확인한다. 후속 작업이 새 업무 이벤트를 만들 때는 해당 업무 트랜잭션에서 같은 수집 절차를 적용한다. Relay 상태 변경, 실행 이력과 DLQ 보관은 다시 Outbox 이벤트를 만들지 않는다.

### 그룹별 실행 상태

| 실행 이력 | 같은 그룹이 다시 받았을 때 | ACK 시점 |
|---|---|---|
| 없음 | 점유 방식은 `PROCESSING`으로 등록한다. 유일 키 충돌 시 기존 상태를 읽는다. 한 트랜잭션 방식은 처리 결과만 저장한다. | 실행 결과를 확인할 때까지 보류 |
| `PROCESSING` | 동일 EventId와 그룹의 점유가 유효하면 처리기를 다시 호출하지 않고 다음 항목으로 진행한다. 만료 시 회차를 올려 인계받고 기존 업무 결과를 먼저 조회한다. | 결과 미확정이면 해당 메시지만 보류 |
| `SUCCEEDED` | 업무 처리를 건너뛴다. | 해당 메시지를 즉시 ACK |
| `FAILED` | 기존 FailureId로 DLQ 보관을 마친다. 처리기를 다시 호출하지 않는다. | `DEAD` 커밋 후 ACK |
| `DEAD` | 격리 상태를 유지한다. 같은 실패의 수동 재시도만 허용한다. | 해당 메시지를 즉시 ACK |

[점유 방식](consumer-group-execution.md#점유-후-실행-leased)은 `heartbeat_at`과 `lease_expires_at`을 함께 갱신한다. PostgreSQL 시각을 기준으로 `PROCESSING`의 해당 회차가 만료되기 전까지 갱신과 성공·실패 확정을 허용한다. 만료 시각부터는 관찰한 상태·회차·만료 시각이 그대로일 때만 인계한다. Redis에서 pending 메시지를 가져온 뒤에도 이 조건을 확인한다. [결정 6](consumer-group-execution.md#설계-결정)에 따라 Core 유즈케이스가 `IJobExecutionRepository`를 호출한다. Infrastructure의 `JobExecutionRepository`가 잠금과 원자적 SQL을 구현한다.

## 장애별 동작

| 관측한 상황 | 자동으로 할 일 | 원본 메시지 처리 |
|---|---|---|
| PostgreSQL·Redis 일시 장애, Relay 중단, 발행 응답 유실 | 지수 backoff와 jitter로 연결·발행을 복구한다. 발행 여부가 불확실하면 같은 EventId를 다시 사용한다. | 발행이 확인될 때까지 Outbox에 보존 |
| Worker 종료·취소, DB 커밋 결과 불명 | pending을 인계받고 실행 이력과 점유 만료 시각을 확인한다. | 결과가 확인될 때까지 ACK 보류 |
| 카탈로그에 없는 이벤트 종류 | 최초 경보 후 다른 메시지를 계속 처리한다. 소비자에 새 종류를 먼저 배포하고 발행을 시작한다. | 해당 메시지만 ACK 보류 |
| `PUBLISHED`이고 유예 시간 이후에도 담당 그룹의 실행 이력이 없음 | `Suspected`로 판단하고 경보만 보낸다. | Outbox 원본 보존 |
| 업무 변경과 실행 성공이 이미 확정됨 | 처리기를 건너뛰고 해당 그룹의 ACK만 복구한다. | ACK |
| 지원하지 않는 버전, 계약 위반, 처리기 누락, 일시 장애로 분류되지 않은 처리 오류 | 첫 실패를 즉시 격리한다. 처리기를 자동으로 다시 호출하지 않는다. | DLQ 기록과 격리 완료 확인 뒤 ACK |
| DLQ 쓰기 또는 ACK 중 장애 | 실패 기록을 보고 누락된 전달·상태 저장·ACK만 복구한다. | 완료된 단계부터 이어서 처리 |
| 유즈케이스가 업무상 실패 결과나 후속 실행 예약을 정상 커밋함 | 해당 호출을 완료로 기록한다. 다음 실행은 도메인 규칙을 따른다. | ACK |

연결 단절이나 점유 상실을 확인한 경우에는 실행 이력과 업무 상태를 다시 읽고 복구한다. 장기 장애에는 경보를 보내고 복구 시도 간격에 상한을 둔다. 인프라 복구 횟수만으로 작업을 DLQ에 보내지 않는다. 결과를 기록하기 전에 프로세스가 종료되면 실행 여부가 불확실하므로 업무 멱등성이 필요하다.

## DLQ 기록과 수동 재시도

1. 처리 실패를 확인하면 해당 실행을 `FAILED`로 저장한다. 이 상태는 DLQ 기록 대기를 뜻한다. 실패 ID, 실패 시각, 오류 코드와 원본 이벤트 참조를 함께 남긴다. [처리기 오류 코드](consumer-group-execution.md#처리-실패-오류-코드)를 우선하고 분류할 수 없으면 `JOB_PROCESSING_FAILED`를 쓴다. DLQ에도 저장한 코드를 그대로 쓴다. 실패 기록 중 DB 연결이 끊기면 ACK를 보류하고 저장 여부부터 확인한다.
2. [DLQ 메시지 계약](../../contracts/events/README.md#dlq-메시지)에 따라 원본 이벤트와 실패 그룹 정보를 DLQ에 저장한다. 성공 응답을 확인하면 DLQ 메시지 ID를 기록하고 실행을 `DEAD`로 확정한다.
3. 그 뒤에 원본 Stream에서 해당 그룹이 읽은 메시지를 ACK한다. `FAILED`를 다시 받으면 DLQ 저장부터, `DEAD`를 다시 받으면 ACK부터 이어간다. DLQ 전송 직후 중단되어 물리적인 중복이 생겨도 `FailureId`로 같은 실패임을 식별한다.
4. 후속 수동 재시도는 권한 있는 운영자가 원인을 해결한 뒤 실패 ID와 사유를 지정해 요청한다. 현재 실패와 일치하는 `DEAD` 행 하나만 원자적으로 점유한다. 원래 EventId와 JobId로 실패한 그룹의 처리기만 호출한다. 공용 Stream에는 재발행하지 않는다. 이미 성공했거나 처리 중인 작업은 다시 시작하지 않는다.
5. 재시도 결과와 요청자를 감사에 남긴다. 성공하면 실패를 해결 처리하고 다시 실패하면 새 실패를 격리한다. 재시도 경로와 관리 API는 [후속 작업](../decisions/follow-up-use-cases.md#dlq-수동-재시도)으로 관리한다.

수동 재시도 기능을 제공하기 전에는 미해결 실패가 격리 상태로 남는다. 특히 TR-06이 중단되면 해당 트리에서 뒤따르는 작업까지 대기할 수 있다. 운영자가 작업을 찾을 수 있도록 경보에 실패 그룹, JobId와 FailureId를 포함한다.

## 업무 재시도와의 경계

- [휴지통](../use-cases/trash-use-cases.md#작업-재시도복구-tr-08)에서 TR-06이 작업 실패를 저장하고 성공을 반환하면 Worker는 ACK한다. TR-08이 업무 정책에 따라 작업을 다시 요청할 때는 새 EventId를 사용한다. 앞선 트리 작업을 기다리는 상태도 정상 결과다.
- [파일 분석](../use-cases/file-analysis-use-cases.md#실행-복구-fa-03)에서 FA-02가 분석 실패를 저장하고 다음 실행을 예약하면 기존 Job은 완료된다. 새 `FileAnalysisPlanned` 이벤트의 `available_at`까지 기다린다.
- TR-08과 FA-03은 복구 후보를 조회하고 실제로 다시 요청하기 전에 해당 그룹의 작업 상태를 확인한다. 이벤트 종류와 대상 PublicId로 관련 Outbox를 찾고 EventId와 그룹으로 실행 이력을 대조한다. 미발행·처리 중·격리 대기·미해결 DLQ 항목을 새 이벤트로 우회하지 않는다. 다른 그룹의 실패나 같은 대상에 대한 별개의 새 업무는 분리한다.

재전달 트랜잭션에서 작업·분석·파일 중 해당 행을 잠근 뒤 `IJobDeliveryStatusReader`로 읽은 기록에 Core의 `JobDeliveryPolicy`를 적용해 [전달 상태](consumer-group-execution.md#7-업무-복구의-전달-상태-조회)를 다시 확인한다. `None` 또는 `Succeeded`일 때만 업무 규칙에 따라 새 요청을 만들 수 있다. `PUBLISHED`이고 담당 그룹의 실행 이력이 없으면 유예 시간까지 `InFlight`, 그 뒤에는 `Suspected`로 판단한다. v1의 TR-08과 FA-03은 `Suspected`에 경보만 보내고 해당 업무를 건너뛴다.

## 보존과 운영

- 정상 처리한 Outbox와 실행 이력의 기본 보존 기간은 14일이다. 모든 담당 그룹의 완료를 확인하고 Stream에서 재전달될 가능성이 없을 때 함께 정리한다. 미처리·미해결 건의 원본, DLQ 항목과 중복 방지 기록은 기간이 지나도 보존한다. 공용 Stream 정리 시 각 그룹의 미확인 메시지와 아직 읽지 않은 구간을 보호한다.
- [전달 유실 의심](consumer-group-execution.md#suspected-경보) 건은 원본을 `PUBLISHED`로 보존한다. v1에서는 Redis와 자동 대조하거나 재발행하지 않는다. Relay가 발행 응답을 받지 못한 경우의 재시도와 기존 pending 인계, ACK 복구는 유지한다.
- 운영 지표는 발행 가능한 가장 오래된 이벤트의 지연, 만료된 점유 수, 그룹별 미처리 건수와 지연, DLQ 기록 대기 시간, 미해결 실패 수다. 최초 격리, 발행 중단, 복구 정체를 경보로 알린다. 로그에는 EventId, 그룹, JobId, FailureId, 오류 코드와 상관관계 ID를 사용한다. payload 원문과 비밀값은 기록하지 않는다.

## 저장소별 수집 경로

업무 변경마다 해당 도메인이 이벤트를 만든다. 유즈케이스는 업무 저장 포트와 `IUnitOfWork`를 호출한다. [상태 변경 없는 재전달](#상태-변경-없는-재전달)만 `IEventCollector`를 직접 사용한다.

| 저장소 | 도메인 행위 | 수집과 저장 조건 |
|---|---|---|
| [ShareLinkWriter](../../src/CloudSharp.Infrastructure/Persistence/Repositories/ShareLinks/ShareLinkWriter.cs) | 생성·정책 변경·활성·비활성·폐기·만료 | 관찰한 버전으로 저장하며 접근 통계를 보존한다. 영구 삭제 시 [ShareLinkRevoker](../../src/CloudSharp.Infrastructure/Persistence/Repositories/ShareLinks/ShareLinkRevoker.cs)가 대상별로 `Revoke`를 호출해 실제 전이한 링크마다 `TARGET_PURGED`를 기록한다. |
| [TrashOperationWriter](../../src/CloudSharp.Infrastructure/Persistence/Repositories/Trash/TrashOperationWriter.cs) | 생성·완료·실패·재시도·재시작 | 생성은 EF로 등록하고, 갱신은 같은 트랜잭션에서 Dapper로 조건을 확인한다. 활성 작업이 같은 대상과 유형을 선점하면 `TRASH_OPERATION_CONFLICT`로 롤백한다. |
| [FileAnalysisWriter](../../src/CloudSharp.Infrastructure/Persistence/Repositories/FileAnalyses/FileAnalysisWriter.cs) | 생성·재예약·완료·부분 완료·실패 | 상태와 할당된 JobId를 함께 대조한다. 실행 순번 충돌은 `ANALYSIS_INVALID_STATE`, 상태·JobId 충돌은 `PRECONDITION_FAILED`로 롤백한다. |
| `FileWriter` | 검사 판정·격리 해제·태그 연결 변경 | 판정과 연결이 실제로 바뀐 경우에만 수집한다. 격리 해제의 필수 감사 저장은 별도 작업이다. |
| `TagWriter` | 사용자 태그 및 자동 태그 생성 | 자동 태그의 중간 저장도 같은 트랜잭션에서 처리한다. |

공유 링크와 휴지통 작업은 등록 시 PostgreSQL 시퀀스에서 내부 ID를 먼저 얻어 관련 행과 Outbox에 사용한다. 공개 이벤트는 Aggregate의 공개 ID를 사용한다. 검증 항목은 [PostgreSQL 통합 테스트 명세](../tests/infrastructure/outbox-integration-test-cases.yaml)에 있다.

업로드 완료 경로를 구현하면 `File.Create`가 남긴 `FileCreated` 한 건을 수집한다. 사용자 정의 역할의 권한 변경·삭제, 시스템 검사 설정 변경은 아직 원천 행위가 없다.

## 구현 순서와 검증 기준

| 단계 | 검증할 결과 |
|---|---|
| 1. Core 이벤트 | 정상 전이만 이벤트를 남긴다. 실패·무변경·복원은 0건이다. 여러 전이의 순서와 발생 당시 값이 유지된다. |
| 2. 수집기와 매핑 | 미등록 타입, 중복 매핑, 스키마 위반과 민감정보 노출을 검출한다. 수집 범위 밖 호출을 거부한다. |
| 3. PostgreSQL 적재 | EF·Dapper 혼합 변경과 이벤트가 함께 커밋·롤백된다. 조건부 쓰기 거절, 저장 생략, 중간 저장 뒤 실패, 재실행, 같은 scope의 다음 트랜잭션을 검증한다. |
| 4. 첫 전환과 확장 | MB-04 멤버 정지를 실제 HTTP 요청으로 실행해 대상자 권한 갱신과 개인 알림을 검증한다. 휴지통과 파일 분석의 재전달, 자동 태그의 중간 저장을 검증한다. |
| 5. Relay | 예약 시각 전에는 발행하지 않는다. 동시 선점과 만료, Redis 중단, `XADD` 직후 종료를 거쳐도 같은 EventId로 복구한다. |
| 6. 그룹별 처리 | 두 그룹이 독립 처리한다. 중복 수신·커밋 직후 ACK 유실에도 업무 결과가 그룹별로 한 번만 반영된다. |
| 7. 격리와 복구 | 첫 처리 실패에 해당 그룹만 격리한다. DLQ 기록 전후 중단 때 실패한 업무를 자동 재실행하지 않는다. TR-08·FA-03은 격리 건을 우회하지 않고 `Suspected`에는 경보만 보낸다. |
| 8. 후속 수동 재시도 | 같은 실패의 동시 요청 중 하나만 실행한다. 성공한 그룹은 건드리지 않는다. 재실패 시 새 FailureId를 추적할 수 있다. |

도메인 테스트는 이벤트의 내용과 건수, 유즈케이스 테스트는 업무 행위와 저장 경계를 검증한다. 적재·동시성은 실제 PostgreSQL에서, 발행·인계·격리는 PostgreSQL과 Redis를 함께 사용한 Worker 통합 테스트에서 검증한다.
