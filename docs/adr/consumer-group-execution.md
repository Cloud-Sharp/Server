# 단일 Worker 프로세스와 소비자 그룹 설계 (제안)

> **1단계 호스트 통합 구현 완료.** 2~6단계의 공통 실행기와 추가 그룹 연결은 제안이다. 후속 설계는 확정하면 [관련 문서](#확정-후-반영할-문서)와 함께 반영한다.

**API 프로세스 1개와 Worker 프로세스 1개를 운영한다.** API는 HTTP와 SSE를 담당한다. Worker는 Outbox Relay와 각 소비자 그룹의 읽기 루프를 함께 실행한다. 그룹마다 소비자를 하나씩 두고 실행 이력, 미확인 메시지, ACK와 실패 격리를 독립적으로 관리한다.

이 문서는 [Outbox와 Worker 설계](outbox-worker.md)의 [그룹별 실행 상태](outbox-worker.md#그룹별-실행-상태), [장애별 동작](outbox-worker.md#장애별-동작), [DLQ 기록](outbox-worker.md#dlq-기록과-수동-재시도)을 구현 단위로 구체화한다. [Worker Job 도메인](../../.llm/domains/worker-job.md)의 Core 계약은 현재 코드 구조에 맞게 조정한다. 스키마는 [worker_job_executions 설계](../../.llm/database/integration-operations.md#worker_job_executions)를 그대로 쓴다.

[운영 구성](#운영-구성) · [현재 코드 변경 범위](#현재-코드-변경-범위) · [구성 요소](#1-구성-요소) · [처리기 등록](#2-처리기-등록) · [실행 방식](#3-실행-방식과-실행-이력) · [실패 분류](#4-처리-결과와-실패-분류) · [DLQ](#5-dlq-기록-절차) · [Redis](#6-redis-소비-규칙) · [전달 상태 조회](#7-업무-복구의-전달-상태-조회) · [설정](#8-그룹별-설정) · [검증](#11-구현-순서와-검증) · [정할 것](#정할-것)

## 운영 구성

같은 `CloudSharp.Api` 빌드 결과물을 기본 모드와 `--worker` 모드로 각각 실행한다. [실행 명령과 전환 절차](../../src/CloudSharp.Api/Workers/README.md)

| 프로세스 | 시작 모드 | 현재 (1단계) | 업무 포트 연결 후 |
|---|---|---|---|
| API × 1 | 기본 실행 | HTTP, `RealtimeHub`, SSE | 동일 |
| Worker × 1 | `--worker` | Relay와 `notification` 소비자 | 같은 프로세스에 `trash`와 `file-analysis` 소비자 추가 |

```mermaid
flowchart LR
    subgraph API["API 프로세스 × 1"]
        Web["HTTP 요청 처리"]
        RT["RealtimeHub · 권한 확인 · SSE"]
    end
    subgraph Worker["Worker 프로세스 × 1"]
        Relay["Outbox Relay"]
        N["notification"]
        T["trash · 후속"]
        F["file-analysis · 후속"]
    end
    Web -->|업무 변경과 이벤트 커밋| DB[(PostgreSQL)]
    DB -->|Outbox 선점| Relay
    Relay -->|XADD| Stream["cloudsharp:events"]
    Stream -->|XREADGROUP| N
    Stream -->|XREADGROUP| T
    Stream -->|XREADGROUP| F
    Stream -->|XREAD| RT
    N -->|영속 알림 저장| DB
    DB -->|사용자별 알림 조회| RT
```

업로드와 분석이 연결되면 업로드 완료 시 파일과 `FileCreated` 한 건을 함께 커밋한다. Relay가 공용 Stream에 발행하면 `file-analysis`가 FA-01로 분석을 계획하고, API는 접근 권한이 있는 연결에 `contents.changed`를 보낸다. SSE는 분석 완료를 기다리지 않는다. API는 그룹에 가입하지 않으며 이 이벤트로 개인 알림을 만들지 않는다. [파일 이벤트 계약](../events/file-events.md)

## 현재 코드 변경 범위

[Program.cs](../../src/CloudSharp.Api/Program.cs)는 [WorkerHost](../../src/CloudSharp.Api/Hosting/WorkerHost.cs)에서 실행 모드를 결정한다. Worker 옵션이 없으면 HTTP와 SSE를 시작한다. `--worker`는 HTTP 서버를 열지 않는다. 기존 `--outbox-relay`와 `--notification-worker`는 각 작업만 단독으로 실행한다. 서로 다른 모드를 섞어 지정하면 시작을 거부한다.

통합 호스트는 `IClock`, PostgreSQL, Redis를 한 번씩 등록하고 [AddOutboxRelay와 AddEventConsumers](../../src/CloudSharp.Infrastructure/Messaging/MessagingServiceCollectionExtensions.cs)를 함께 호출한다. [OutboxRelayWorker](../../src/CloudSharp.Api/Workers/OutboxRelayWorker.cs)와 [NotificationWorker](../../src/CloudSharp.Api/Workers/NotificationWorker.cs)는 각각 `BackgroundService`로 실행한다. 두 루프는 독립적으로 대기하고 재시도하며 호스트가 종료될 때 함께 중지 요청을 받는다.

이 단계에서는 `EventCatalog`, Outbox와 실행 이력 스키마, Redis 그룹 이름, SSE 계약을 유지한다. `trash`와 `file-analysis`는 현재 소비 루프와 업무 포트 연결이 남아 있어 호스트를 합치는 것만으로 실행되지 않는다.

## 현재 소비자 구현과 한계

현재 소비자 그룹은 `notification` 하나다. [NotificationGroupConsumer](../../src/CloudSharp.Infrastructure/Messaging/RedisStreams/NotificationGroupConsumer.cs)가 Redis 읽기·인계·ACK·DLQ 쓰기를 맡고, [NotificationJob](../../src/CloudSharp.Infrastructure/Notifications/NotificationJob.cs)이 실행 이력과 알림 저장을 맡는다.

| 현재 동작 | 다른 그룹에 적용할 때의 문제 |
|---|---|
| 그룹 이름(`Consumers.Notification`)과 처리 로직이 코드에 고정되어 있다. | 그룹을 더할 때마다 소비 루프와 실행 이력 코드를 복제해야 한다. |
| 한 트랜잭션 안에서 advisory lock, 기존 이력 확인, 알림 저장, `SUCCEEDED` 등록을 모두 끝낸다. `PROCESSING`은 저장하지 않고 `attempt`는 항상 1이다. | TR-06·FA-01·FA-02·FA-04는 자체 트랜잭션을 연다. [EfCoreTransactionExecutor](../../src/CloudSharp.Infrastructure/Persistence/Transactions/EfCoreTransactionExecutor.cs)는 중첩 트랜잭션을 거부하므로 업무 변경과 성공 기록을 한 트랜잭션에 넣을 수 없다. |
| `XAUTOCLAIM` 최소 유휴 시간이 30초다. | Redis 유휴 시간은 마지막 전달부터 센다. 몇 분 걸리는 TR-06·FA-02를 실행 중일 때 배포로 프로세스가 잠시 겹치면 새 소비자가 진행 중인 메시지를 인계받을 수 있다. |
| 한 항목에서 예외가 나면 같은 배치의 남은 항목을 처리하지 않는다. | 식별할 수 없는 항목이 인계될 때마다, 함께 인계된 항목도 다음 유휴 시간까지 밀린다. |
| 카탈로그에 없는 이벤트 종류는 담당 밖으로 보고 ACK한다. | 새 종류를 모르는 이전 버전 Worker가 먼저 받으면 그 그룹은 이벤트를 영영 처리하지 못한다. |
| [TR-08](../../src/CloudSharp.Core/UseCases/Trash/Recoveries/RecoverTrashOperationsUseCase.cs)과 [FA-03](../../src/CloudSharp.Core/UseCases/FileAnalyses/Recoveries/RecoverFileAnalysesUseCase.cs)은 전달 상태를 확인하지 않고 새 EventId로 다시 요청한다. | DLQ에 격리된 작업이 새 이벤트로 자동 재실행된다. [업무 재시도와의 경계](outbox-worker.md#업무-재시도와의-경계)와 출시 게이트를 어긴다. |

`.llm` 설계는 Core에 `IWorkerJobDispatcher`, `IJobExecutionRepository`, Stream·DLQ 포트를 두지만 코드에는 아직 없다.

## 범위

- **포함** — Worker 호스트 통합, 공통 실행기와 그룹별 처리기, 실행 이력, ACK와 DLQ, 업무 복구용 전달 상태 조회, 설정과 관측, 검증 기준
- **제외** — 그룹별 프로세스 배포와 자동 확장, 운영 이벤트의 구독 대상 변경, DLQ 수동 재시도와 조회 API([후속 유즈케이스](../decisions/follow-up-use-cases.md#dlq-수동-재시도)), Redis 데이터 유실 대조([보존과 운영](outbox-worker.md#보존과-운영)), 실행 이력 보존 정리
- 현재 [EventRoute.Group](../../src/CloudSharp.Core/Messaging/EventCatalog.cs)은 이벤트 종류별 담당 그룹을 최대 하나 지정한다. 화면 갱신은 별도 필드인 `Screen`으로 결정한다. 호스트를 합쳐도 이 라우팅 규칙은 같다.

## 그룹별 처리 흐름

```mermaid
flowchart TD
    R["XAUTOCLAIM 또는 XREADGROUP"] --> D{"이름과 EventId를 읽을 수 있나"}
    D -->|아니오| H1["보류: ACK 안 함, 경보"]
    D -->|예| K{"카탈로그에 있는 종류인가"}
    K -->|아니오| H1
    K -->|예| G{"이 그룹 담당인가"}
    G -->|아니오| A["ACK"]
    G -->|예| E["실행 이력 등록 또는 조회"]
    E -->|SUCCEEDED, DEAD| A
    E -->|FAILED| Q["같은 FailureId로 DLQ 기록"]
    E -->|다른 Worker가 점유 중| H2["보류"]
    E -->|새 실행, 만료 점유 인계| X["처리기 실행"]
    X -->|Succeeded| S["SUCCEEDED 확정"] --> A
    X -->|확정 실패| F["FAILED 확정"] --> Q
    Q --> DD["DEAD 확정"] --> A
    X -->|일시 장애, Deferred, 점유 상실| H2
```

## 1. 구성 요소

| 위치 | 구성 요소 (제안) | 책임 |
|---|---|---|
| Core / Abstractions/Messaging | `IJobHandler`, `JobContext`, `JobOutcome`, `JobMode` | 그룹, 이벤트 종류, 지원 버전, 실행 방식을 선언한다. 처리 결과는 `Succeeded`·`Failed(code)`·`Deferred` 중 하나다. |
| Core / UseCases/Workers | 그룹별 처리기 | 이벤트를 유즈케이스 명령으로 바꾸고, 유즈케이스 결과를 `JobOutcome`으로 바꾼다. 업무 판단은 유즈케이스에 남긴다. |
| Core / Messaging | `JobFailurePolicy` | `Result` 오류를 일시 장애와 확정 실패로 나눈다. 단위 테스트로 고정한다. |
| Core / Abstractions/Messaging | `IConsumerGroupRunner` | `INotificationConsumer`를 대체한다. 지정한 그룹의 배치 하나를 처리한다. |
| Core / Abstractions/Messaging | `IJobDeliveryStatusReader` | TR-08·FA-03이 다시 요청하기 전에 전달 상태를 읽는다. [7절](#7-업무-복구의-전달-상태-조회) |
| Infrastructure / Messaging | `ConsumerGroupRunner` | Redis 읽기·인계·유휴 시간 갱신·ACK, 처리기 실행과 heartbeat를 맡는다. |
| Infrastructure / Messaging | `JobExecutionStore` | 실행 이력의 등록, 인계, heartbeat, 확정, 격리 완료를 맡는다. 점유 비교에는 PostgreSQL 시각을 쓴다. |
| Infrastructure / Messaging/DeadLetter | `DeadLetterWriter` | [DLQ 메시지 계약](../../contracts/events/README.md#dlq-메시지)대로 `cloudsharp:events:dlq`에 쓴다. |
| Api / Hosting | `WorkerHost` | `--worker` 모드에서 호스트 하나를 만들고 Relay와 활성 그룹별 서비스를 등록한다. 시작 전에 설정과 처리기를 검증한다. |
| Api / Workers | `OutboxRelayWorker`, 그룹별 `ConsumerGroupWorker` | Relay는 발행을, 각 소비자는 자기 그룹의 읽기와 재시도를 맡는다. |

### 한 호스트에서 실행하는 방법

- 공통 실행기로 전환할 때 `NotificationWorker`를 `notification`용 `ConsumerGroupWorker`로 교체한다. 같은 그룹을 읽는 기존 서비스와 새 서비스를 중복 등록하지 않는다.
- 활성 그룹마다 `IHostedService` 팩터리로 `ConsumerGroupWorker` 인스턴스를 하나씩 등록한다. 실행기 코드는 공통으로 쓰고 consumer 이름, 인계 커서, 재시도 대기 시간은 그룹별로 둔다. Relay와 그룹들을 한 루프에서 순서대로 기다리지 않는다.
- Redis 연결은 프로세스 안에서 공유한다. Relay는 배치마다, 소비자는 처리 항목마다 DI scope를 열어 `AppDbContext`와 트랜잭션을 분리한다. 오래 걸리는 파일 분석 중에도 Relay와 다른 그룹은 계속 처리할 수 있다.
- 일시 장애는 해당 루프에서 대기 후 재시도한다. 처리 실패는 해당 그룹의 [DLQ 절차](#5-dlq-기록-절차)를 따른다. 호스트 자체가 종료되면 발행과 모든 그룹의 소비가 함께 멈춘다. API는 계속 요청을 받을 수 있으나 새 이벤트는 Relay가 복귀할 때까지 Outbox에 쌓이고 그에 따른 SSE도 늦어진다.

실행기 알고리즘은 [PostgresOutboxRelay](../../src/CloudSharp.Infrastructure/Messaging/OutboxRelay/PostgresOutboxRelay.cs)처럼 Infrastructure에 둔다. pending 인계, 유휴 시간 갱신, ACK 순서가 Redis의 동작 방식과 분리되지 않기 때문이다. 그래서 `.llm`의 `IJobExecutionRepository`는 Core 포트가 아니라 Infrastructure 내부 구성 요소로 둔다(제안). 대신 실패 분류처럼 판단만 하는 부분은 Core에 둔다.

`.llm`의 나머지 계약은 다음과 같이 옮긴다. `IWorkerJobDispatcher`의 역할은 `IJobHandler` 등록과 실행기의 처리기 선택이 맡는다. Stream 소비 포트는 `IConsumerGroupRunner`로, DLQ 포트는 Infrastructure 내부의 `DeadLetterWriter`로 바뀐다.

## 2. 처리기 등록

```csharp
// (제안) Core/Abstractions/Messaging
public enum JobMode { Transactional, Leased }

public sealed record JobContext(
    Guid JobId, int Attempt, string ConsumerGroup, string ConsumerName, Guid SourceEventId)
{
    /// <summary>도메인 점유에 넘기는 회차별 소유자. 인계받으면 바뀐다.</summary>
    public string LeaseOwner => $"{JobId:N}:{Attempt}";
}

public abstract record JobOutcome
{
    public sealed record Succeeded(string? ResultJson = null) : JobOutcome;
    public sealed record Failed(string ErrorCode) : JobOutcome;
    public sealed record Deferred : JobOutcome;
}

public interface IJobHandler
{
    string ConsumerGroup { get; }
    string EventType { get; }
    IReadOnlySet<int> SupportedVersions { get; }
    JobMode Mode { get; }
    int ContractVersion { get; }

    /// <summary>점유를 잃거나 종료를 요청받으면 토큰이 취소된다.</summary>
    Task<Result<JobOutcome>> HandleAsync(
        JobContext context, StreamEvent message, CancellationToken cancellationToken);
}
```

| 그룹 | 이벤트 (v1) | 호출 | 방식 | 다시 실행해도 안전한 근거 |
|---|---|---|---|---|
| `notification` | [알림 수신자](../events/consumer-groups.md#알림-수신자)의 10종 | `NotificationProjection.Plan` 후 `INotificationStore.StageAsync` | 한 트랜잭션 | 알림과 실행 이력을 같은 트랜잭션에 저장한다. `(recipient_user_id, source_event_id, type)`가 유일하다. |
| `file-analysis` | `FileCreated` | [FA-01](../use-cases/file-analysis-use-cases.md#분석-계획-fa-01) `PlanFileAnalysesCommand(aggregatePublicId)` | 점유 | 파일·유형별 실행이 이미 있으면 만들지 않는다. `ux_file_analyses_execution`이 중복을 막는다. |
| `file-analysis` | `FileAnalysisPlanned` | [FA-02](../use-cases/file-analysis-use-cases.md#분석-실행-fa-02) `ExecuteFileAnalysisCommand(analysisPublicId, JobId)` | 점유 | 실행 상태와 JobId를 대조한다. 두 곳에서 실행돼도 [먼저 커밋한 결과만 남는다](../use-cases/file-analysis-use-cases.md#동시성). |
| `file-analysis` | `MalwareScanDisabled` | [FA-04](../use-cases/file-analysis-use-cases.md#스캔-중지-처리-fa-04) `CancelPendingMalwareScansCommand(occurredAt)` | 점유 | 끈 시각 이전에 계획된 `PENDING` 검사만 취소한다. 다시 실행하면 대상이 없다. |
| `trash` | `TrashOperationRequested` | [TR-06](../use-cases/trash-use-cases.md#작업-처리-tr-06) `ProcessTrashOperationCommand(aggregatePublicId, LeaseOwner)` | 점유 | 작업 상태, 도메인 lease, cursor로 이미 처리한 batch를 건너뛴다. |

- `(그룹, 이벤트 종류)`마다 처리기는 하나다. Worker를 시작할 때 활성 그룹의 등록을 [EventCatalog](../../src/CloudSharp.Core/Messaging/EventCatalog.cs)와 대조한다. 담당 종류의 처리기가 누락되거나 중복된 경우, 담당 밖의 처리기가 있는 경우에는 어떤 루프도 시작하지 않는다. 실행 중 `JOB_HANDLER_NOT_FOUND`는 안전장치로 남긴다.
- 처리기는 payload의 공개 ID만 쓴다. 내부 숫자 ID를 얻으려고 Outbox를 조회하지 않는다.
- 한 트랜잭션 처리기는 자체 트랜잭션을 열지 않고, 실행기의 트랜잭션에 변경을 등록한다. `Deferred`를 돌려줄 수 없다.
- 점유 처리기는 자체 트랜잭션을 여는 유즈케이스를 부른다. 같은 JobId로 다시 불려도 도메인 상태를 보고 이미 끝낸 일을 건너뛰어야 한다.
- `ContractVersion`은 `job_version`에 저장한다. 처리 계약이 호환되지 않게 바뀌면 올린다.
- 아직 연결하지 않은 유즈케이스는 공개 기본 생성자로 만들어져 `DEPENDENCY_UNAVAILABLE`을 돌려준다. 실행기는 이를 일시 장애로 보고 ACK하지 않으므로 메시지가 계속 쌓인다. 포트가 준비되지 않은 그룹은 실행하지 않는다.

## 3. 실행 방식과 실행 이력

### 한 트랜잭션 (Transactional)

현재 알림 처리 방식을 그대로 일반화한다.

1. 트랜잭션을 열고 `pg_advisory_xact_lock`으로 `{group}/{eventId}`를 잠가 같은 이벤트의 동시 처리를 직렬화한다.
2. 실행 이력이 있으면 [그 상태대로](#이미-실행-이력이-있을-때) 끝낸다.
3. 없으면 처리기를 호출한다. `Succeeded`면 업무 변경과 `SUCCEEDED` 행을 함께 커밋한다. `PROCESSING`은 저장하지 않는다.
4. 확정 실패면 업무 변경을 롤백하고, 별도 트랜잭션에서 `FAILED` 행만 저장한다.
5. 일시 장애면 아무것도 저장하지 않고 ACK하지 않는다.

### 점유 후 실행 (Leased)

| 단계 | 조건부 SQL의 요지 | 결과 |
|---|---|---|
| 등록 | `INSERT … (status 'PROCESSING', attempt 1, heartbeat_at now()) ON CONFLICT (source_event_id, consumer_group) DO NOTHING` | 삽입되면 점유자다. |
| 인계 | `UPDATE … SET attempt = attempt + 1, consumer_name, source_stream_id, heartbeat_at = now() WHERE job_id = :id AND status = 'PROCESSING' AND attempt = :관찰 AND heartbeat_at + :lease <= now()` | 1행이면 점유자다. 0행이면 다시 읽어 판단한다. |
| heartbeat | `UPDATE … SET heartbeat_at = now() WHERE job_id = :id AND status = 'PROCESSING' AND attempt = :내 회차`, 그리고 자기 pending 항목에 `XCLAIM … JUSTID` | 0행이면 점유를 잃은 것이다. 처리기를 취소한다. |
| 성공 | `UPDATE … SET status = 'SUCCEEDED', completed_at = now(), result_json WHERE … attempt = :내 회차` | 1행이면 ACK한다. 0행이면 ACK하지 않는다. |
| 실패 | `UPDATE … SET status = 'FAILED', failure_id, last_error_code, completed_at = now() WHERE … attempt = :내 회차` | [DLQ 절차](#5-dlq-기록-절차)로 넘어간다. |
| 대기 | 갱신하지 않고 heartbeat를 멈춘다. | 점유가 만료된 뒤 다음 전달이 인계한다. |

- 점유 판단에는 Relay처럼 PostgreSQL 시각을 쓴다. 만료 시각은 `heartbeat_at`에 그룹 lease를 더해 계산하므로 스키마는 바꾸지 않는다(제안).
- heartbeat는 처리기와 다른 DI scope와 연결에서 실행한다. `AppDbContext`는 동시에 쓸 수 없고, 처리기의 트랜잭션 중에 같은 컨텍스트로 갱신하면 실행기가 중첩으로 거부한다.
- `attempt`는 점유 회차다. `TrashOperation.Attempt`·`FileAnalysis.Attempt` 같은 업무 재시도 수와는 별개다.
- 업무를 커밋한 뒤 `SUCCEEDED`를 기록하기 전에 중단되면, 다음 회차가 처리기를 다시 부른다. 이 틈은 [Worker Job 설계](../../.llm/domains/worker-job.md#장애-복구)가 허용한 범위이고, 앞 표의 재실행 근거로 막는다.
- 작은 결과 요약(예: TR-06의 작업 상태와 원인 코드)은 `result_json`에 둘 수 있다. payload와 개인정보는 넣지 않는다.

### 이미 실행 이력이 있을 때

| 상태 | 한 트랜잭션 | 점유 후 실행 | ACK |
|---|---|---|---|
| `SUCCEEDED` | 처리기를 건너뛴다(`JOB_DUPLICATE`). | 같다. | 즉시 |
| `DEAD` | 처리기를 건너뛴다. | 같다. | 즉시 |
| `FAILED` | 같은 FailureId로 DLQ 기록부터 이어간다. | 같다. | `DEAD` 확정 뒤 |
| `PROCESSING`, 점유 유효 | 해당 없음 | 처리하지 않고 보류한다. | 하지 않음 |
| `PROCESSING`, 점유 만료 | 해당 없음 | 회차를 올려 인계한다. | 결과 확정 뒤 |

### 도메인 점유와의 관계

TR-06은 `TrashOperation`의 `WorkerId`·`LeaseExpiresAt`으로, FA-02는 `FileAnalysis`의 `JobId`로 업무 점유를 따로 확인한다. 실행 이력의 점유는 누가 실행 결과를 확정하고 ACK할지를 정한다. 업무 데이터를 지키는 것은 도메인 점유다.

- **휴지통 (제안).** TR-06의 `WorkerId`에 `LeaseOwner`(`{JobId}:{attempt}`, 최대 43자)를 넘긴다. 인계 뒤 이전 회차가 batch를 저장하려 하면 [TrashOperationWriter](../../src/CloudSharp.Infrastructure/Persistence/Repositories/Trash/TrashOperationWriter.cs)의 점유 조건에서 거절된다. 실행 이력 lease와 TR-06 lease는 같은 길이로 둔다. 이전 회차의 도메인 lease가 아직 유효하면 TR-06이 `PROCESSING`을 돌려주고, 처리기는 `Deferred`로 끝내 lease가 만료된 뒤 다시 시도한다.
- **파일 분석.** FA-02에는 실행 이력의 JobId를 넘긴다. JobId는 회차가 바뀌어도 같으므로 인계 전후의 두 회차가 같은 실행을 처리할 수 있다. [FA 동시성](../use-cases/file-analysis-use-cases.md#동시성)대로 먼저 커밋한 결과만 남고 결과도 같으므로 회차를 따로 구분하지 않는다.

## 4. 처리 결과와 실패 분류

| 관측 | 분류 | 실행 이력 | ACK |
|---|---|---|---|
| 담당 그룹이 다른 종류 | 범위 밖 | 없음 | 즉시 |
| 카탈로그에 없는 종류 | 보류 (제안, 지금은 ACK) | 없음 | 하지 않음. 경보 |
| 이름이나 EventId를 읽을 수 없음 | 보류 | 없음 | 하지 않음. 경보. 같은 배치의 다른 항목은 계속 처리 |
| 지원하지 않는 버전, `EventCatalog.IsValid` 실패 | 확정 실패 `JOB_SCHEMA_UNSUPPORTED` | `FAILED` → `DEAD` | `DEAD` 뒤 |
| 처리기 없음 | 확정 실패 `JOB_HANDLER_NOT_FOUND` | `FAILED` → `DEAD` | `DEAD` 뒤 |
| `Succeeded` | 성공 | `SUCCEEDED` | 확정 뒤 |
| `Failed(code)`, 일시 장애가 아닌 `Result.Fail` | 확정 실패, 오류 코드는 아래 참고 | `FAILED` → `DEAD` | `DEAD` 뒤 |
| 처리되지 않은 예외 | 확정 실패 `JOB_PROCESSING_FAILED` | `FAILED` → `DEAD` | `DEAD` 뒤 |
| `DEPENDENCY_UNAVAILABLE`, DB·Redis 가용성 예외, 시간 초과, 종료에 따른 취소 | 일시 장애 | 그대로 | 하지 않음 |
| `Deferred` | 대기 | 그대로 | 하지 않음 |
| heartbeat나 확정 시 회차 불일치 | 점유 상실 `JOB_LEASE_LOST` | 그대로 (새 점유자 소유) | 하지 않음 |

- 일시 장애와 점유 상실은 실패로 세지 않고 DLQ에도 보내지 않는다. [장애별 동작](outbox-worker.md#장애별-동작)대로 인프라 복구 횟수만으로는 격리하지 않는다.
- 예상할 수 있는 경합(다른 회차가 먼저 끝냄, 선행 작업 대기)은 처리기가 `Succeeded`나 `Deferred`로 바꿔 돌려준다. 실행기가 일시 장애로 보는 `Result` 오류는 `DEPENDENCY_UNAVAILABLE` 하나뿐이다.
- **오류 코드 (제안).** 처리기가 돌려준 `Result.Fail`의 첫 `ErrorCode`를 `last_error_code`와 DLQ의 `errorCode`에 쓴다(예: `RESOURCE_NOT_FOUND`). 코드가 없으면 `JOB_PROCESSING_FAILED`다. 지금 알림은 모든 처리 실패를 `JOB_PROCESSING_FAILED`로 남긴다.
- **카탈로그에 없는 종류 (제안).** 보류하고 경보한다. 새 이벤트 종류는 2단계로 배포한다. 먼저 Worker와 API에 새 종류를 읽을 수 있는 버전을 배포하고, 그다음에 해당 이벤트를 발생시킨다.

### 처리기별 결과 대응

| 처리기 | 유즈케이스 결과 | JobOutcome |
|---|---|---|
| TR-06 | 작업 `COMPLETED`, 또는 업무 실패를 저장한 `FAILED` | `Succeeded`. `TRASH_RETRY_EXHAUSTED`면 원래 원인을 Error 로그와 지표로 남긴다([TR-06 실패](../use-cases/trash-use-cases.md#작업-처리-tr-06)). |
| TR-06 | `PENDING` (앞선 작업 대기) | `Succeeded`. 선행 작업이 끝나면 새 요청 이벤트가 온다. |
| TR-06 | `PROCESSING` (다른 소유자의 도메인 lease가 유효하거나, lease를 잃고 중단) | `Deferred` |
| TR-06 | `RESOURCE_NOT_FOUND` | 확정 실패. 요청과 이벤트를 같은 트랜잭션에 저장하므로 작업이 없으면 정합성 문제다. |
| FA-01 | 파일이 없거나 계획 대상이 아님 (유즈케이스는 성공을 반환) | `Succeeded` |
| FA-02 | 이미 끝난 실행, 또는 다른 JobId가 처리 중 (유즈케이스는 성공을 반환) | `Succeeded` |
| FA-04 | 성공 | `Succeeded` |
| 알림 | 수신자 없음 (`Plan`이 null) | `Succeeded` |

## 5. DLQ 기록 절차

현재 알림의 절차를 모든 그룹에 그대로 적용한다.

1. `FAILED`를 확정한다. `failure_id`(UUIDv7), `last_error_code`, `completed_at`과 함께, 실패를 처음 확인한 전달의 `source_stream_id`를 남긴다.
2. [DLQ 메시지 계약](../../contracts/events/README.md#dlq-메시지)대로 `cloudsharp:events:dlq`의 `failure` 필드에 쓴다. `event`에는 받은 공용 이벤트 원문을 넣는다. payload가 손상됐어도 원문 그대로 넣는다.
3. `DEAD`를 확정한다. `job_id`, `status = 'FAILED'`, `failure_id`, `attempt`가 관찰한 값과 같을 때만 `dlq_message_id`와 함께 바꾼다.
4. 원본을 ACK한다.

- 2와 3 사이에서 중단되면 같은 FailureId의 DLQ 메시지가 둘 생길 수 있다. 계약대로 FailureId가 같으면 한 건으로 본다.
- 경보 로그에는 그룹, EventId, JobId, FailureId, 오류 코드만 남긴다. payload와 예외 메시지는 남기지 않는다.
- DLQ Stream은 자동으로 읽지도, 잘라내지도 않는다. 정리 기준은 수동 재시도 설계에서 정한다.

## 6. Redis 소비 규칙

- 공용 Stream에 `notification`, `trash`, `file-analysis` 그룹을 둔다. 활성 그룹의 이름은 재시작해도 유지하고, consumer 이름은 시작할 때마다 `{group}-{인스턴스 ID}`로 새로 만든다. 그룹이 없을 때만 `0-0`에서 만들고 `NOGROUP`이면 다시 만든다.
- 매번 `XAUTOCLAIM`으로 인계할 pending을 먼저 확인하고, 없으면 `XREADGROUP >`로 새 항목을 읽는다. 각 그룹은 한 번에 한 항목만 실행한다. 그룹 간에는 서로의 완료를 기다리지 않는다.
- 점유 그룹은 `XAUTOCLAIM` 최소 유휴 시간을 lease보다 길게 둔다. 실행 중인 처리기는 heartbeat 때마다 자기 pending 항목을 `XCLAIM … JUSTID`로 다시 가져와 유휴 시간을 0으로 되돌린다. 그래서 다른 Worker가 살아 있는 작업을 가져가지 않는다.
- 항목은 하나씩 독립적으로 실행한다. 한 항목의 예외가 다른 항목의 처리나 ACK를 막지 않는다.
- ACK는 범위 밖으로 판단했을 때, `SUCCEEDED`·`DEAD`를 확정한 뒤, 또는 이미 끝난 실행을 확인했을 때만 한다.
- pending 중에 Stream에서 지워진 항목(`XAUTOCLAIM`의 삭제 ID)은 Error 로그와 지표로 남긴다. 복구는 Redis 유실 대조에서 한다.

### 종료와 재시작

1. 종료 신호를 받으면 Relay의 신규 선점과 모든 그룹의 신규 읽기를 함께 중단한다. 공통 실행기는 진행 중인 작업을 그룹별 유예 시간 안에 마무리하고 남은 작업을 취소한다. 유예 시간은 동시에 계산하며 호스트 종료 제한은 가장 긴 유예보다 길게 둔다.
2. 결과를 확정하지 못한 메시지는 ACK하지 않는다. 재시작한 Relay는 발행 대기 행과 점유가 만료된 행을 같은 EventId로 발행한다. 이미 발행한 이벤트도 응답 유실로 다시 전달될 수 있다.
3. 재시작한 소비자는 같은 그룹의 pending을 인계받고 `(source_event_id, consumer_group)`로 실행 상태를 확인한다. 유효한 점유는 기다리고 완료된 업무는 반복하지 않는다. Worker가 한 개여도 이 복구 절차가 필요하다.

## 7. 업무 복구의 전달 상태 조회

TR-08과 FA-03이 새 EventId로 다시 요청하기 전에 확인할 Core 포트를 둔다(제안).

```csharp
// (제안) Core/Abstractions/Messaging
public enum JobDeliveryState { None, Unpublished, InFlight, Succeeded, Quarantined, Suspected }

public interface IJobDeliveryStatusReader
{
    /// <summary>대상의 가장 최근 이벤트와 담당 그룹의 실행 상태를 읽는다. 재전달 트랜잭션 안에서 호출한다.</summary>
    Task<Result<JobDeliveryState>> ReadLatestAsync(
        string eventType, Guid aggregatePublicId, CancellationToken cancellationToken = default);
}
```

| 상태 | 판정 | 복구가 할 일 |
|---|---|---|
| `None` | 그 대상·종류의 Outbox 행이 없다(보존 기간 경과 포함). | 업무 규칙대로 새로 요청할 수 있다. |
| `Unpublished` | 가장 최근 행이 `PENDING`·`PROCESSING`이다. | 건너뛴다. Relay가 발행한다. |
| `InFlight` | `PUBLISHED`이고 담당 그룹 실행이 `PROCESSING`이거나, 아직 실행 이력이 없지만 발행 후 유예 시간 이내다. | 건너뛴다. |
| `Succeeded` | 담당 그룹이 `SUCCEEDED`다. | 도메인 상태가 여전히 멈춰 있으면 새로 요청할 수 있다. |
| `Quarantined` | 실행이 `FAILED`·`DEAD`이거나 Outbox 행이 `DEAD`다. | 건너뛴다. 수동 재시도 대상이다. |
| `Suspected` | `PUBLISHED`인데 유예 시간이 지나도 실행 이력이 없다. | 건너뛰고 경보한다. v1에서는 Redis 유실 대조로 처리한다. |

- 조회는 기존 인덱스로 충분하다. Outbox의 `idx_outbox_recovery`(`event_type, aggregate_public_id, occurred_at`)와 실행 이력의 `(source_event_id, consumer_group)` 유일 인덱스를 쓴다.
- 담당 그룹은 `EventCatalog`의 경로로 정한다.
- 재전달 트랜잭션에서 작업·분석 행을 잠근 뒤 호출한다. 그래야 두 복구 Worker가 같은 대상을 동시에 요청하지 않는다.
- 예를 들어 TR-06이 업무 실패를 저장하고 끝난 작업은 `Succeeded`이므로 TR-08이 `Retry`할 수 있다. 처리 중 예외로 격리된 작업은 `Quarantined`이므로 건너뛴다.
- `Suspected`를 원래 EventId로 다시 발행하는 방법(Outbox 행을 `PENDING`으로 되돌리는 등)은 Outbox 상태 전이를 바꾸므로 여기서 정하지 않는다.
- 적용하려면 두 복구 유즈케이스의 재전달 분기와 `ITrashMaintenanceReader`·`IFileAnalysisMaintenanceReader` 계약을 고쳐야 한다. [TR-08](../use-cases/trash-use-cases.md#작업-재시도복구-tr-08)·[FA-03](../use-cases/file-analysis-use-cases.md#실행-복구-fa-03) 문서와 Core 테스트 명세를 먼저 고친다.

## 8. 그룹별 설정

활성 그룹은 `WorkerHost`에 명시적으로 등록한다. 첫 배포에서는 `notification`만 등록한다. `trash`와 `file-analysis`는 각 그룹의 처리기와 업무 포트가 준비되면 같은 호스트에 추가한다. 그룹을 지정하는 실행 옵션은 두지 않는다.

공통 실행기는 활성 그룹의 `Workers:ConsumerGroups:{group}` 설정을 시작할 때 검증한다. 아래 시간은 제안값이며 P2-09·P3 시험 뒤 확정한다.

| 설정 | `notification` | `trash` | `file-analysis` | 검증 |
|---|---|---|---|---|
| 실행 방식 | 한 트랜잭션 | 점유 | 점유 | 처리기 선언과 같아야 한다. |
| lease | 없음 | 60초 | 60초 | heartbeat 간격의 3배 이상 |
| heartbeat 간격 | 없음 | 20초 | 20초 | |
| `XAUTOCLAIM` 최소 유휴 시간 | 30초 | 90초 | 90초 | 점유 그룹은 lease보다 길어야 한다. |
| 그룹 내 동시 실행 수 | 1 | 1 | 1 | 초기 운영은 그룹당 한 건씩 처리한다. |
| 종료 유예 | 10초 | 30초 | 30초 | Host 종료 제한보다 짧아야 한다. |

[Trash 유즈케이스](../use-cases/trash-use-cases.md#추가로-정할-항목)가 Worker 설계로 넘긴 설정 중 lease 길이는 이 표로 정한다. TR-06의 도메인 lease도 60초로 둔다. batch 하나가 lease보다 충분히 짧게 끝나도록 batch 크기를 P2-09 시험에서 정한다. 최대 시도 수, 재시도 간격, TR-07·TR-08·TR-09의 주기는 이 문서의 범위가 아니다.

## 9. 관측

로그 필드는 EventId, EventType, ConsumerGroup, JobId, Attempt, Stream 메시지 ID, CorrelationId(헤더), 결과, ErrorCode, FailureId다. 결과는 성공, 확정 실패, 일시 장애, 대기, 점유 상실, 중복, 범위 밖 중 하나다.

| 지표 | 출처 |
|---|---|
| Worker 실행 여부, 재시작 횟수 | 프로세스 관리자 |
| 발행 대기 건수, 가장 오래된 발행 가능 행의 지연 | [Relay 점검 SQL](../../src/CloudSharp.Infrastructure/Messaging/OutboxRelay/README.md#점검-sql) |
| 그룹별 처리 결과 수, 처리 시간 | 실행기 |
| 그룹별 미확인 건수, 가장 오래된 유휴 시간 | `XPENDING` 요약 |
| 그룹 지연(아직 읽지 않은 항목) | `XINFO GROUPS` |
| 점유가 만료된 실행 수, 기준을 넘은 회차 | `worker_job_executions`의 `(status, heartbeat_at, id)` 인덱스 |
| DLQ 기록 대기 건수와 최장 대기 시간 | `FAILED` 행, `(consumer_group, completed_at, id)` 인덱스 |
| 미해결 격리 수 | `DEAD` 행 |
| 식별 불가 항목, 카탈로그 밖 항목 | 실행기 |

Worker 중단과 Relay 발행 정체는 전체 전달에 영향을 주므로 별도로 경보한다. 그룹별로는 최초 격리, DLQ 기록 대기 정체, 점유 만료 증가, 기준을 넘은 회차(반복된 `Deferred`나 인계), 식별 불가 항목을 감시한다. 지표 이름과 대시보드는 P1-09·P4-03에서 정한다.

## 10. 기존 동작과 달라지는 점

| 항목 | 현재 (1단계) | 후속 제안 |
|---|---|---|
| 실행 구성 | API 1개와 `--worker` 1개. Worker에서 Relay와 알림 소비자를 함께 실행 | 같은 호스트에 그룹별 소비자 추가 |
| Redis 소비 | `notification`만 실행 | 준비된 그룹마다 소비자 1개. API는 계속 그룹 없이 `XREAD` 사용 |
| 호스트 중단 영향 | Relay와 알림이 함께 중단되고 재시작 후 각자 복구 | 추가 그룹도 같은 방식으로 복구 |
| 카탈로그에 없는 종류 | ACK | 보류와 경보, 2단계 배포 |
| 처리 실패의 오류 코드 | 항상 `JOB_PROCESSING_FAILED` | 처리기 오류 코드 우선 |
| 배치 중 예외 | 남은 항목 중단 | 항목별로 격리 |
| 소비 포트 | `INotificationConsumer` | `IConsumerGroupRunner` |
| 알림 실행 이력 | 한 트랜잭션 방식 | 변경 없음 |
| 스키마 | 현재 `worker_job_executions` | 변경 없음 |

## 11. 구현 순서와 검증

| 단계 | 내용 | 검증 |
|---|---|---|
| 1 (완료) | `--worker`와 `WorkerHost`에 기존 Relay와 알림 서비스를 함께 등록했다. | [실행 모드 단위 테스트](../../tests/CloudSharp.Api.Tests/Hosting/WorkerHostTests.cs)와 [두 프로세스 통합 테스트](../../tests/CloudSharp.Api.IntegrationTests/Realtime/EventStreamEndpointTests.Worker.cs) |
| 2 | Core 계약(`IJobHandler`, `JobContext`, `JobOutcome`)과 `JobFailurePolicy` | Core 단위 테스트로 실패 분류를 검증한다. |
| 3 | 공통 실행기, 실행 이력 저장소, DLQ 쓰기, 그룹 설정과 시작 검증. 알림을 한 트랜잭션 처리기로 옮긴다. | 기존 알림·SSE 통합 테스트를 통과한다. 설정 오류, 처리기 누락·중복이 있으면 시작하지 않는다. |
| 4 | 점유 방식, heartbeat, 유휴 시간 갱신, 종료 처리. 같은 호스트에 테스트용 두 번째 그룹을 등록한다. | 아래 그룹별 독립 처리와 복구 검증을 통과한다. |
| 5 | `IJobDeliveryStatusReader`, TR-08·FA-03 수정 | 상태별 재요청 여부 |
| 6 | `trash`·`file-analysis` 처리기와 업무 포트를 연결한다. | P2-09·P3에서 활성 그룹이 늘어도 Worker가 하나이고 그룹별 결과가 독립적인지 확인한다. |

### 두 프로세스 검증

- 기본 모드와 `--worker`를 한 번씩 시작한다. API에만 HTTP와 SSE가 열리고 Worker에만 Relay와 알림 소비 루프가 하나씩 실행된다. 두 실행 옵션을 혼합하면 시작을 거부한다.
- 기존 [알림·SSE 통합 테스트](../../tests/CloudSharp.Api.IntegrationTests/Realtime/EventStreamEndpointTests.Outbox.cs)의 멤버 정지 시나리오를 두 프로세스로 검증한다. 테스트에서 Relay나 소비자를 직접 호출하지 않아도 API 요청 후 화면 갱신 신호와 영속 알림이 전달된다.
- 알림 소비가 지연되는 동안에도 Relay가 다음 이벤트를 발행한다. Worker를 중단한 동안 API에서 커밋한 이벤트가 재시작 후 발행되고, 이전에 커밋한 알림은 ACK 유실 후에도 중복 저장되지 않는다.

### 그룹별 독립 처리와 복구

4단계에서는 테스트용 구독 정보로 두 그룹에 같은 이벤트를 배정해 [ADR 6단계](outbox-worker.md#구현-순서와-검증-기준)를 검증한다. 운영 `EventCatalog`의 단일 그룹 매핑은 유지한다.

[Worker 통합 테스트](../../tests/CloudSharp.Worker.IntegrationTests/)에서 PostgreSQL과 Redis로 다음을 확인한다.

- 같은 호스트의 두 그룹이 독립적으로 실행된다. 한 그룹에서 장시간 작업하거나 실패를 격리하는 동안 다른 그룹은 다음 메시지까지 처리하고 ACK한다.
- 종료 요청 직후 신규 선점과 읽기가 멈춘다. 유예 시간 안에 완료하지 못한 항목은 재시작한 단일 Worker가 인계한다.
- 같은 EventId가 두 번 발행돼도 그룹별 실행 이력은 하나이고, 처리기는 동시에 한 곳에서만 실행된다.
- 업무를 커밋한 뒤 `SUCCEEDED` 기록 전에 중단하면 다음 회차가 인계하고, 업무 결과는 한 번만 반영된다.
- lease보다 오래 걸리는 처리기의 메시지를 다른 Worker가 가져가지 않는다.
- 점유를 잃은 회차의 성공·실패 확정과 도메인 쓰기가 거절된다.
- `FAILED` 커밋 뒤 DLQ 쓰기 전, 또는 DLQ 쓰기 뒤 `DEAD` 확정 전에 중단해도 같은 FailureId로 끝나고 처리기를 다시 부르지 않는다.
- 식별 불가 항목과 카탈로그 밖 항목은 ACK하지 않고, 같은 배치의 다른 항목은 처리된다.
- `Deferred`는 ACK하지 않고, lease가 만료된 뒤 인계되어 끝난다.
- 복구 유즈케이스는 `Unpublished`·`InFlight`·`Quarantined`·`Suspected`에서 새 이벤트를 만들지 않는다.

## 정할 것

1. **처리 실패의 오류 코드:** 처리기 오류 코드 우선(제안) / `JOB_PROCESSING_FAILED`를 유지하고 원인은 `result_json`에 둔다.
2. **카탈로그에 없는 종류:** 보류와 2단계 배포(제안) / 지금처럼 ACK한다.
3. **TR-06 `WorkerId`:** `{JobId}:{attempt}`(제안) / Worker 인스턴스 이름
4. **점유 만료 계산:** `heartbeat_at`에 그룹 lease를 더한다(제안, 스키마 변경 없음) / Relay의 `locked_until`처럼 `lease_expires_at` 열을 추가한다.
5. **`Suspected` 전달의 복구:** v1은 경보만 한다(제안) / 같은 EventId로 재발행하는 경로를 Outbox 상태 전이에 더한다.
6. **Core 계약 범위:** 실행 이력 저장소를 Infrastructure 내부에 둔다(제안) / `.llm`대로 `IJobExecutionRepository`를 Core 포트로 둔다.

## 확정 후 반영할 문서

- [Outbox와 Worker 설계](outbox-worker.md)의 운영 구성, 그룹별 실행 상태, 장애별 동작과 업무 복구 시 전달 상태 조회
- [Worker Job 도메인](../../.llm/domains/worker-job.md): Core 계약과 실행 방식
- [소비자 그룹](../events/consumer-groups.md)의 단일 Worker 구성과 그룹별 실행 방식
- [이벤트 계약](../../contracts/events/README.md): 카탈로그 밖 종류의 처리, DLQ `errorCode`
- [Trash 유즈케이스](../use-cases/trash-use-cases.md)의 TR-06 Worker 설정과 TR-08, [FileAnalysis 유즈케이스](../use-cases/file-analysis-use-cases.md)의 FA-03
- [Worker 실행](../../src/CloudSharp.Api/Workers/README.md)의 전환 절차와 [Redis 소비 규칙](../../src/CloudSharp.Infrastructure/Messaging/RedisStreams/README.md), [Compose](../../deploy/compose/README.md)와 [systemd](../../deploy/systemd/README.md)의 실행 명령
