# TrashOperation 이벤트

[TrashOperation](../../src/CloudSharp.Core/Domain/TrashOperations/TrashOperation.cs)이 휴지통 이동·복원·영구 삭제 작업의 요청, 완료, 실패를 작업 단위로 기록한다. 하위 File·Folder마다, batch 진행마다 이벤트를 남기지 않는다. [공통 규칙](README.md#공통-규칙) · [TrashOperation 도메인 설계](../../.llm/domains/trash-operation.md#이벤트) · [Trash 유즈케이스](../use-cases/trash-use-cases.md)

## 이벤트 목록

| 이벤트 | 기록하는 행위 | 기록 조건 | 추가 정보 | 소비자 |
|---|---|---|---|---|
| `TrashOperationRequested` | `Create`, `Retry`, `Restart` | 작업을 만들거나 `FAILED` 작업을 `PENDING`으로 되돌림 | 없음 | `trash` |
| `TreeTrashed` | `Complete` | `Trash` 작업을 `COMPLETED`로 끝냄 | `SpacePublicId`, `MountPublicId` | Realtime `contents.changed` · `trash.changed` |
| `TreeRestored` | `Complete` | `Restore` 작업을 `COMPLETED`로 끝냄 | `SpacePublicId`, `MountPublicId` | Realtime `contents.changed` · `trash.changed` |
| `TreePurged` | `Complete` | `Purge` 작업을 `COMPLETED`로 끝냄 | `SpacePublicId`, `MountPublicId`, `RequesterPublicId?` | `notification` + Realtime `contents.changed` · `trash.changed` |
| `TrashOperationFailed` | `Fail` | 점유한 작업을 `FAILED`로 끝냄 | `SpacePublicId`, `MountPublicId`, `RequesterPublicId?`, `ErrorCode` | `notification` + Realtime `trash.changed` |

상태가 그대로인 재전달은 복구 흐름이 작업마다 `TrashOperationRequested`를 만들어 [공통 수집기](../adr/outbox-worker.md#상태-변경-없는-재전달)에 등록한다. 선행 작업이 끝나 대기 작업을 깨울 때와 TR-08의 순수 재전달이 여기에 속한다. 같은 요청을 도메인과 공통 수집기에서 함께 기록하지 않는다.

## Record 정의

```csharp
using CloudSharp.Core.Domain.Common.Event;

namespace CloudSharp.Core.Domain.TrashOperations.Event;

public sealed record TrashOperationRequested(
    Guid TrashOperationPublicId, DateTimeOffset OccurredAt)
    : DomainEvent(OccurredAt);

public sealed record TreeTrashed(
    Guid TrashOperationPublicId, Guid SpacePublicId, Guid MountPublicId, DateTimeOffset OccurredAt)
    : DomainEvent(OccurredAt);

public sealed record TreeRestored(
    Guid TrashOperationPublicId, Guid SpacePublicId, Guid MountPublicId, DateTimeOffset OccurredAt)
    : DomainEvent(OccurredAt);

public sealed record TreePurged(
    Guid TrashOperationPublicId, Guid SpacePublicId, Guid MountPublicId, Guid? RequesterPublicId, DateTimeOffset OccurredAt)
    : DomainEvent(OccurredAt);

public sealed record TrashOperationFailed(
    Guid TrashOperationPublicId, Guid SpacePublicId, Guid MountPublicId, Guid? RequesterPublicId, string ErrorCode, DateTimeOffset OccurredAt)
    : DomainEvent(OccurredAt);
```

`TrashOperation`에는 버전이 없어 `Version`을 두지 않는다. (기본값 1) `ErrorCode`는 `Fail`에 넘긴 작업 실패 코드다.

## 기록하지 않는 경우

- `Start`의 점유와 `Advance`의 진행 기록
- 점유가 끝났거나 다른 Worker가 점유한 작업에 대한 `Complete`·`Fail` 실패
- 재시도 횟수를 다 써서 관리자 재시작이 필요한 작업의 `Retry` 실패
- 작업이 하위 File·Folder에 적용하는 휴지통 전이

## 공개 계약

[공개 계약](../../contracts/events/README.md#이벤트-목록)에서 `TrashOperationRequested`는 `trash` 그룹의 TR-06을 실행한다. 결과에는 `spacePublicId`와 `mountPublicId`가 있다. 완료 시 목록과 휴지통을 함께, 실패 시 휴지통을 갱신한다. `TreePurged`와 `TrashOperationFailed`에는 요청자가 있으면 `requesterPublicId`를 담는다.

영구 삭제가 완료되거나 실패 코드가 `TRASH_RETRY_EXHAUSTED`로 확정된 경우에만 요청자에게 개인 알림을 저장한다. 요청자가 없는 보존 기간 만료 작업과 재시도 중인 실패에는 개인 알림을 만들지 않는다. [알림 수신자](consumer-groups.md#알림-수신자)

## 구현할 때 바꿀 코드

- [ADR](../adr/outbox-worker.md#스냅샷과-예약-작업)에 따라 [쓰기 포트](../../src/CloudSharp.Core/Abstractions/Persistence/Trash/ITrashOperationWriter.cs)가 도메인을 받도록 `AddAsync(TrashOperation operation, …)`와 `TryUpdateAsync(TrashOperation change, TrashOperationSnapshot observed, …)`로 바꾼다. 완료·실패 이벤트는 점유 조건을 통과한 갱신에서만 수집한다.
- 대기 해제와 TR-08의 순수 재전달은 `IEventCollector`로 전환했다. 생성·재시도·재시작·완료·실패를 수집하는 저장소를 연결할 때 `ITrashOperationEventWriter`를 제거한다.
