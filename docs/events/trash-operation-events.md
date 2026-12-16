# TrashOperation 이벤트

[TrashOperation](../../src/CloudSharp.Core/Domain/TrashOperations/TrashOperation.cs)이 휴지통 이동·복원·영구 삭제 작업의 요청, 완료, 실패를 작업 단위로 기록한다. 하위 File·Folder마다, batch 진행마다 이벤트를 남기지 않는다. [공통 규칙](README.md#공통-규칙) · [TrashOperation 도메인 설계](../../.llm/domains/trash-operation.md#이벤트) · [Trash 유즈케이스](../use-cases/trash-use-cases.md)

## 이벤트 목록

| 이벤트 | 기록하는 행위 | 기록 조건 | 추가 정보 | 소비자 |
|---|---|---|---|---|
| `TrashOperationRequested` | `Create`, `Retry`, `Restart` | 작업을 만들거나 `FAILED` 작업을 `PENDING`으로 되돌림 | 없음 | `trash` (TR-06) |
| `TreeTrashed` | `Complete` | `Trash` 작업을 `COMPLETED`로 끝냄 | 없음 | 없음 |
| `TreeRestored` | `Complete` | `Restore` 작업을 `COMPLETED`로 끝냄 | 없음 | 없음 |
| `TreePurged` | `Complete` | `Purge` 작업을 `COMPLETED`로 끝냄 | 없음 | 없음 |
| `TrashOperationFailed` | `Fail` | 점유한 작업을 `FAILED`로 끝냄 | `ErrorCode` | 없음 |

상태가 그대로인 재전달은 복구 흐름이 작업마다 `TrashOperationRequested`를 만들어 [공통 수집기](../adr/outbox-worker.md#상태-변경-없는-재전달)에 등록한다. 선행 작업이 끝나 대기 작업을 깨울 때와 TR-08의 순수 재전달이 여기에 속한다. 같은 요청을 도메인과 공통 수집기에서 함께 기록하지 않는다.

## Record 정의

```csharp
using CloudSharp.Core.Domain.Common.Event;

namespace CloudSharp.Core.Domain.TrashOperations.Event;

public sealed record TrashOperationRequested(Guid TrashOperationPublicId, DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);

public sealed record TreeTrashed(Guid TrashOperationPublicId, DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);

public sealed record TreeRestored(Guid TrashOperationPublicId, DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);

public sealed record TreePurged(Guid TrashOperationPublicId, DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);

public sealed record TrashOperationFailed(
    Guid TrashOperationPublicId, string ErrorCode, DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);
```

`TrashOperation`에는 버전이 없어 `Version`을 두지 않는다. (기본값 1) `ErrorCode`는 `Fail`에 넘긴 작업 실패 코드다.

## 기록하지 않는 경우

- `Start`의 점유와 `Advance`의 진행 기록
- 점유가 끝났거나 다른 Worker가 점유한 작업에 대한 `Complete`·`Fail` 실패
- 재시도 횟수를 다 써서 관리자 재시작이 필요한 작업의 `Retry` 실패
- 작업이 하위 File·Folder에 적용하는 휴지통 전이

## 공개 계약

모든 이벤트를 같은 이름의 [공개 계약](../../contracts/events/README.md#이벤트-목록)으로 보낸다. [`trash` 그룹](consumer-groups.md#그룹)은 `TrashOperationRequested`를 받아 TR-06을 실행한다. 완료·실패 이벤트로 요청자에게 알릴지는 알림 설계에서 정한다. `TrashOperationFailed`의 payload에는 `errorCode`를 담는다.

## 구현할 때 바꿀 코드

- [ADR](../adr/outbox-worker.md#스냅샷과-예약-작업)에 따라 [쓰기 포트](../../src/CloudSharp.Core/Abstractions/Persistence/Trash/ITrashOperationWriter.cs)가 도메인을 받도록 `AddAsync(TrashOperation operation, …)`와 `TryUpdateAsync(TrashOperation change, TrashOperationSnapshot observed, …)`로 바꾼다. 완료·실패 이벤트는 점유 조건을 통과한 갱신에서만 수집한다.
- `ITrashOperationEventWriter`는 생성·재시도·재시작·완료·실패와 순수 재전달을 모두 전환한 뒤 제거한다.
