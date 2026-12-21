# ShareLink 이벤트

[ShareLink](../../src/CloudSharp.Core/Domain/ShareLinks/ShareLink.cs)가 생성, 정책 변경, 상태 전이를 기록한다. [공통 규칙](README.md#공통-규칙) · [ShareLink 도메인 설계](../../.llm/domains/share-link.md#이벤트) · [Share Link 유즈케이스](../use-cases/share-link-use-cases.md)

## 이벤트 목록

| 이벤트 | 기록하는 행위 | 기록 조건 | 추가 정보 | 소비자 |
|---|---|---|---|---|
| `ShareLinkCreated` | `Create` | 링크를 만듦 | `SpacePublicId`, `MountPublicId` | Realtime `share-links.changed` |
| `ShareLinkUpdated` | `UpdatePolicy` | 정책이 바뀌거나 비밀번호를 바꾸거나 없앰 | `SpacePublicId`, `MountPublicId` | Realtime `share-links.changed` |
| `ShareLinkDisabled` | `Disable` | `ACTIVE → DISABLED` | `SpacePublicId`, `MountPublicId` | Realtime `share-links.changed` |
| `ShareLinkActivated` | `Activate` | `DISABLED → ACTIVE` | `SpacePublicId`, `MountPublicId` | Realtime `share-links.changed` |
| `ShareLinkExpired` | `Expire` | 만료 시각이 지난 링크를 `EXPIRED`로 저장 | `SpacePublicId`, `MountPublicId` | Realtime `share-links.changed` |
| `ShareLinkRevoked` | `Revoke` | 링크를 `REVOKED`로 바꿈 | `SpacePublicId`, `MountPublicId`, `Reason` | Realtime `share-links.changed` |

폐기 사유는 직접 폐기 `Direct`와 대상 영구 삭제 `TargetPurged` 두 값이다. 영구 삭제로 여러 링크를 폐기하면 실제로 상태가 바뀐 링크마다 한 건을 남긴다. 일괄 만료도 링크마다 기록한다.

## Record 정의

```csharp
using CloudSharp.Core.Domain.Common.Event;

namespace CloudSharp.Core.Domain.ShareLinks.Event;

public enum ShareLinkRevocationReason { Direct, TargetPurged }

public sealed record ShareLinkCreated(
    Guid ShareLinkPublicId, long Version, Guid SpacePublicId, Guid MountPublicId, DateTimeOffset OccurredAt)
    : DomainEvent(OccurredAt);

public sealed record ShareLinkUpdated(
    Guid ShareLinkPublicId, long Version, Guid SpacePublicId, Guid MountPublicId, DateTimeOffset OccurredAt)
    : DomainEvent(OccurredAt);

public sealed record ShareLinkDisabled(
    Guid ShareLinkPublicId, long Version, Guid SpacePublicId, Guid MountPublicId, DateTimeOffset OccurredAt)
    : DomainEvent(OccurredAt);

public sealed record ShareLinkActivated(
    Guid ShareLinkPublicId, long Version, Guid SpacePublicId, Guid MountPublicId, DateTimeOffset OccurredAt)
    : DomainEvent(OccurredAt);

public sealed record ShareLinkExpired(
    Guid ShareLinkPublicId, long Version, Guid SpacePublicId, Guid MountPublicId, DateTimeOffset OccurredAt)
    : DomainEvent(OccurredAt);

public sealed record ShareLinkRevoked(
    Guid ShareLinkPublicId, long Version, Guid SpacePublicId, Guid MountPublicId, ShareLinkRevocationReason Reason, DateTimeOffset OccurredAt)
    : DomainEvent(OccurredAt);
```

정책 값은 담지 않는다. (기본값 2) 링크 토큰과 해시, 비밀번호 해시, 운영자가 입력한 사유도 담지 않는다.

## 기록하지 않는 경우

- 정책과 비밀번호가 그대로인 `UpdatePolicy`와 이미 같은 상태에서 호출한 `Disable`·`Activate`
- 이미 폐기·만료된 링크의 `Revoke`·`Expire` 멱등 성공. 버전도 바뀌지 않는다.
- 만료 시각이 지났지만 아직 저장하지 않은 상태 계산(`GetEffectiveStatus`)
- 다운로드 횟수 집계와 접근 시각 갱신. `ShareLinkAccessed`는 v1에서 남기지 않는다.

## 공개 계약

[공개 계약](../../contracts/events/README.md#이벤트-목록)에 `aggregateVersion`, `spacePublicId`와 `mountPublicId`를 담는다. `ShareLinkRevoked`의 `reason`은 `Direct`를 `DIRECT`로, `TargetPurged`를 `TARGET_PURGED`로 보낸다. `share-links.changed`에는 링크 식별자·토큰·정책을 싣지 않는다.

## 저장 경로

[ShareLinkWriter](../../src/CloudSharp.Infrastructure/Persistence/Repositories/ShareLinks/ShareLinkWriter.cs)는 생성·정책·상태 변경을 등록할 때 이벤트를 수집한다. [폐기 예시](../adr/outbox-worker.md#공유-링크-폐기-예시)도 같은 경로를 사용한다.

- 도메인에 Space와 Mount의 공개 ID가 없으면 저장 전에 수집기가 해당 키를 조회한다. `Revoke`의 기본 사유는 `Direct`다.
- [IShareLinkRevoker](../../src/CloudSharp.Core/Abstractions/Persistence/ShareLinks/IShareLinkRevoker.cs)가 영구 삭제를 처리할 때 링크마다 `Revoke(now, TargetPurged)`를 호출하고 조건부 쓰기 성공을 확인한다.
- 변경 없는 요청은 이벤트를 남기지 않는다. 관찰한 버전이 달라지거나 다운로드 한도 제약을 위반하면 링크 변경과 이벤트를 함께 롤백한다.
