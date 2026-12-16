# 도메인 이벤트

도메인이 새 Aggregate 생성과 실제 상태 전이를 기록하는 불변 record의 정의다. 수집과 Outbox 적재는 [Transactional Outbox와 Worker 설계](../adr/outbox-worker.md#도메인-이벤트의-발생)를, 외부로 보내는 이름과 payload는 [이벤트 목록과 메시지 계약](../../contracts/events/README.md#이벤트-목록)을 따른다. 이 문서는 그 사이에서 도메인이 무엇을 언제 기록하는지 정한다.

Core에는 공통 타입 [IDomainEvent](../../src/CloudSharp.Core/Domain/Common/Event/IDomainEvent.cs), [DomainEvent](../../src/CloudSharp.Core/Domain/Common/Event/DomainEvent.cs), [AggregateRoot](../../src/CloudSharp.Core/Domain/Common/Event/AggregateRoot.cs)만 있다. 업무별 record, 행위의 `Raise` 호출, 매퍼와 수집기는 아직 없고 유즈케이스는 [업무별 EventWriter 7개](../../src/CloudSharp.Core/Abstractions/Messaging)를 쓴다. 전환 순서는 [기존 포트 전환](../adr/outbox-worker.md#기존-포트-전환)을 따른다. "(기본값 N)"으로 표시한 내용은 [기본값](#기본값)에 근거와 고르지 않은 대안을 적었다.

## 공통 규칙

### Record 형태

업무별 이벤트는 `DomainEvent`를 상속한 `sealed record`다. 위치 매개변수는 아래 순서를 따른다. (기본값 3)

| 순서 | 필드 | 규칙 |
|---|---|---|
| 1 | `{Aggregate}PublicId` | 이벤트를 남긴 Aggregate의 `PublicId`다. `ShareLinkPublicId`처럼 대상 이름을 붙인다. 같은 종류의 다른 대상과 구분해야 하면 `Source`·`Target`을 앞에 붙인다. |
| 2 | `Version` | 변경을 적용한 뒤의 Aggregate 버전이다. 생성 이벤트는 1이다. 버전이 없는 Aggregate는 이 필드를 두지 않는다. (기본값 1) |
| 3 | 업무 추가 정보 | 도메인별 문서에 정한 값만 담는다. 사유·결과는 enum이나 `ErrorCodes` 값으로, 다른 대상은 PublicId로 담는다. (기본값 2) |
| 4 | `OccurredAt` | 행위에 전달한 UTC `now`다. 마지막에 두고 `DomainEvent(OccurredAt)`에 넘긴다. |

`EventId`는 `DomainEvent`가 생성자에서 발급하므로 매개변수로 받지 않는다. 다음 값은 담지 않는다. (기본값 2)

- 내부 숫자 ID. Outbox의 `aggregate_id`·`space_id`·`actor_user_id`는 v1에서 비워 둔다.
- 토큰과 그 해시, 비밀번호, 파일 경로와 저장소 키, 파일 본문
- 이름·색상처럼 사용자가 입력한 값과 운영자가 입력한 자유 형식 사유
- Aggregate 참조와 나중에 바뀔 수 있는 컬렉션

이벤트 파일은 `src/CloudSharp.Core/Domain/<Aggregate 폴더>/Event/<이벤트 이름>.cs`에 하나씩 둔다. 이벤트에만 쓰는 enum도 같은 폴더에 둔다. (기본값 3)

### 기록 시점

[ADR](../adr/outbox-worker.md#도메인-이벤트의-발생)에서 정한 규칙이다.

- 새 Aggregate 생성과 실제 상태 전이가 성공한 뒤에만 `Raise`한다. 검증·전이 실패, 같은 값으로의 변경, 멱등 성공, `Reconstitute`와 조회에서는 기록하지 않는다.
- 하나의 변경을 여러 객체가 함께 처리하면 기록하는 주체를 한 곳으로 정한다. 도메인별 문서의 "기록하는 행위" 열이 그 주체다.
- 한 행위가 여러 종류의 변경을 일으키면 종류마다 이벤트를 남긴다. 이 이벤트들은 같은 `Version`을 담고 도메인별 문서의 표 순서대로 기록한다. (기본값 4)
- 상태 전이 없이 작업을 다시 전달할 때만 복구 흐름이 같은 record를 만들어 [공통 수집기](../adr/outbox-worker.md#상태-변경-없는-재전달)에 등록한다.

### 공개 계약과의 관계

ADR에 따라 매퍼는 도메인 이벤트 타입별로 공개 계약을 고른다. 그래서 record 하나가 같은 이름의 공개 `eventType` 하나에 대응한다. 판정이나 결과에 따라 공개 이름이 달라지면 상태 필드를 둔 record 하나가 아니라 이름별 record로 나눈다.

| 공통 필드·Outbox 열 | 값의 출처 |
|---|---|
| `eventId`, `occurredAt` | `EventId`, `OccurredAt` |
| `aggregateType`, `aggregatePublicId` | 이벤트 타입이 속한 Aggregate와 첫 매개변수 |
| payload의 `aggregateVersion` | `Version`. 공개 계약에 이 필드가 있는 이벤트만 보낸다. |
| `available_at` | `FileAnalysisPlanned.AvailableAt`. 나머지 이벤트는 `OccurredAt`이다. |

공개 이벤트를 새로 등록하면 [계약 변경](../../contracts/events/README.md#계약-변경) 절차와 함께 이 문서에 record와 소비자를 정의한다. 도메인별 문서의 소비자 열은 이벤트를 받는 그룹이나 Realtime 소비자이고, 없음이면 모든 그룹이 읽고 바로 ACK한다. 그룹 구성은 [소비자 그룹](consumer-groups.md)에 있다.

## 도메인별 이벤트

공개 계약이 있는 도메인은 아래 8개다. Mount와 시스템 설정은 2026-12-16에 SSE 화면 갱신과 FA-04를 위해 추가했다. Mount 변경을 알리는 SSE 연결과 전송은 [API 레이어](../adr/outbox-worker.md#sse-전달-책임)가 담당하고, Stream은 [Realtime 소비자](consumer-groups.md#realtime-소비자)가 읽는다.

| 도메인 | 이벤트 | 문서 |
|---|---|---|
| File | `FileCreated`, `FileRenamed`, `FileMoved`, `FileScanPassed`, `FileScanFailed`, `FileMalwareDetected`, `FileMalwareReleased`, `FileTagsChanged` | [File 이벤트](file-events.md) |
| Folder | `FolderCreated`, `FolderRenamed`, `FolderMoved` | [Folder 이벤트](folder-events.md) |
| Tag | `TagCreated`, `TagUpdated`, `TagDeleted`, `TagsMerged` | [Tag 이벤트](tag-events.md) |
| ShareLink | `ShareLinkCreated`, `ShareLinkUpdated`, `ShareLinkDisabled`, `ShareLinkActivated`, `ShareLinkExpired`, `ShareLinkRevoked` | [ShareLink 이벤트](share-link-events.md) |
| TrashOperation | `TrashOperationRequested`, `TreeTrashed`, `TreeRestored`, `TreePurged`, `TrashOperationFailed` | [TrashOperation 이벤트](trash-operation-events.md) |
| FileAnalysis | `FileAnalysisPlanned`, `FileAnalysisCompleted`, `FileAnalysisPartiallyCompleted`, `FileAnalysisFailed` | [FileAnalysis 이벤트](file-analysis-events.md) |
| Mount | `MountCreated`, `MountUpdated`, `MountArchived`, `MountReactivated`, `MountPermissionsChanged` | [Mount 이벤트](mount-events.md) |
| 시스템 설정 | `MalwareScanDisabled` | [시스템 설정 이벤트](system-settings-events.md) |

### 2차 범위

아래 도메인은 [도메인 설계](../../.llm/domains)에 이벤트 이름만 있고 공개 계약과 소비자가 없다. 공개 계약을 등록할 때 정의를 추가한다. (기본값 5)

| 도메인 | 도메인 설계의 이벤트 | 비고 |
|---|---|---|
| Space | `SpaceCreated`, `SpaceUpdated`, `SpaceQuotaChanged`, `SpaceArchived`, `SpaceDeletionStarted`, `SpaceDeleted`, `SpaceOwnershipTransferred` | `Reactivate`에 대응하는 이벤트가 없다. |
| SpaceMembership | `SpaceMemberJoined`, `SpaceMemberRolesReplaced`, `SpaceMemberSuspended`, `SpaceMemberActivated`, `SpaceMemberLeft`, `SpaceMemberRemoved` | |
| SpaceInvite | `SpaceInviteCreated`, `SpaceInviteAccepted`, `SpaceInviteRevoked`, `SpaceInviteExpired` | |
| User | `UserRegistered`, `UserProfileChanged`, `UserPasswordChanged`, `UserSuspended`, `UserActivated`, `UserDeleted`, `UserSystemRoleChanged` | 외부 payload에는 `UserPublicId`만 담는다. |
| UserSession | `UserLoggedIn`, `UserLoggedOut`, `UserSessionsRevoked` | Session은 Redis에 저장하므로 PostgreSQL Outbox와 같은 트랜잭션에 담을 수 없다. |
| Upload, DownloadGrant, McpCredential | 각 도메인 설계 참조 | Core 도메인 모델이 아직 없다. |

SpaceRole, WorkerJob은 도메인 설계에 이벤트가 없다. AuditEvent, Notification, OutboxEvent, FileReservation은 업무 이벤트를 남기지 않는다.

## 기본값

2026-12-16에 모두 확정했다.

| 기본값 | 내용 | 고르지 않은 대안 |
|---|---|---|
| 1 | `FileAnalysis`와 `TrashOperation`의 이벤트에는 `Version`을 두지 않는다. 두 Aggregate는 상태와 lease로 동시성을 확인하고 테이블에도 버전 열이 없다. 공개 계약에도 `aggregateVersion`이 없다. | 두 테이블에 `version` 열을 추가하고 도메인과 저장소의 조건부 갱신을 바꾼다. |
| 2 | 추가 정보는 공개 payload와 Outbox 열에 쓰는 값만 담는다. 사용자 입력 값과 내부 숫자 ID는 담지 않고 Outbox의 내부 추적 열은 v1에서 비운다. | 변경 전후 값과 `SpaceId` 같은 내부 ID를 함께 담는다. |
| 3 | 매개변수 순서는 `{Aggregate}PublicId`, `Version`, 추가 정보, `OccurredAt`이다. 파일은 `Domain/<Aggregate 폴더>/Event/`에 하나씩 둔다. | Aggregate 파일 옆에 두거나 Aggregate별 파일 하나에 모은다. |
| 4 | 한 행위가 남긴 여러 이벤트는 같은 `Version`을 담고 표 순서대로 기록한다. 예를 들어 `UpdateNameAndParent`는 `FileRenamed` 다음에 `FileMoved`를 남긴다. | 이벤트마다 버전을 올린다. 행위 한 번에 버전이 한 번 오르는 지금 도메인과 맞지 않는다. |
| 5 | 2차 범위 도메인은 공개 계약과 소비자가 생길 때 정의한다. | 지금 모두 내부 전용 이벤트로 정의하고 매퍼에서 제외한다. |
