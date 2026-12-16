# Mount 이벤트

[Mount](../../src/CloudSharp.Core/Domain/Mounts/Mount.cs)가 개설, 설정 변경, 보관·재활성화, 권한 덮어쓰기 변경을 기록한다. 클라이언트는 SSE로 변경 신호를 받아 Mount 목록과 상세의 `myAccess`를 다시 조회한다. [공통 규칙](README.md#공통-규칙) · [Mount 도메인 설계](../../.llm/domains/mount.md) · [Mount 유즈케이스](../use-cases/mount-use-cases.md)

2026-12-16에 [소비자 그룹](consumer-groups.md)을 정한 뒤 모두 확정했다. 변경 신호는 [Realtime 소비자](consumer-groups.md#realtime-소비자)가 공용 Stream에서 읽는다. 이벤트는 [공개 계약](../../contracts/events/README.md#이벤트-목록)과 [Mount 도메인 설계](../../.llm/domains/mount.md#이벤트)에, `mounts.changed` 신호는 [SSE 계약](../../.llm/api/notifications-mcp.md#4-sse)에 반영했다.

SSE 연결 관리와 클라이언트 전송은 [단일 API 인스턴스](../adr/outbox-worker.md#sse-전달-책임)가 담당한다. "(기본값 MN)"으로 표시한 내용은 [기본값](#기본값)에 고르지 않은 대안과 함께 적었다.

## 이벤트 목록

| 이벤트 | 기록하는 행위 | 기록 조건 | 추가 정보 | 소비자 |
|---|---|---|---|---|
| `MountCreated` | `Create` | Mount를 개설함. 초기 덮어쓰기도 이 한 건에 포함 | `SpacePublicId` | Realtime `mounts.changed` |
| `MountUpdated` | `UpdateSettings` | 이름이나 접근 범위가 실제로 바뀜. 둘 다 바뀌어도 한 건 | `SpacePublicId` | Realtime `mounts.changed` |
| `MountArchived` | `Archive` | `ACTIVE → ARCHIVED` | `SpacePublicId` | Realtime `mounts.changed` |
| `MountReactivated` | `Reactivate` | `ARCHIVED → ACTIVE` | `SpacePublicId` | Realtime `mounts.changed` |
| `MountPermissionsChanged` | `SetOverwrite` | 한 대상의 덮어쓰기를 추가·교체·제거함 | `SpacePublicId` | Realtime `mounts.changed` |

설정·상태·덮어쓰기는 같은 Mount 버전을 공유하므로 모든 이벤트의 `Version`은 그 변경을 적용한 뒤의 Mount 버전이다. (기본값 M1)

## Record 정의

```csharp
using CloudSharp.Core.Domain.Common.Event;

namespace CloudSharp.Core.Domain.Mounts.Event;

public sealed record MountCreated(
    Guid MountPublicId, long Version, Guid SpacePublicId, DateTimeOffset OccurredAt)
    : DomainEvent(OccurredAt);

public sealed record MountUpdated(
    Guid MountPublicId, long Version, Guid SpacePublicId, DateTimeOffset OccurredAt)
    : DomainEvent(OccurredAt);

public sealed record MountArchived(
    Guid MountPublicId, long Version, Guid SpacePublicId, DateTimeOffset OccurredAt)
    : DomainEvent(OccurredAt);

public sealed record MountReactivated(
    Guid MountPublicId, long Version, Guid SpacePublicId, DateTimeOffset OccurredAt)
    : DomainEvent(OccurredAt);

public sealed record MountPermissionsChanged(
    Guid MountPublicId, long Version, Guid SpacePublicId, DateTimeOffset OccurredAt)
    : DomainEvent(OccurredAt);
```

이름, 접근 범위, 덮어쓰기 대상과 권한 집합은 담지 않는다. (기본값 2) Mount는 덮어쓰기 대상을 내부 Role·User ID로만 가지므로 대상의 PublicId도 없다.

## 기록하지 않는 경우

- 이름·접근 범위가 그대로인 `UpdateSettings`, 같은 집합으로 교체하거나 없는 덮어쓰기를 제거하는 `SetOverwrite`. 버전도 바뀌지 않는다.
- 보관된 Mount의 `Archive`와 `ACTIVE` Mount의 `Reactivate`. 409로 실패한다.
- Space Role 권한, 멤버십 상태, Space 보관에 따른 유효 권한 변경은 [Space 접근 이벤트](space-access-events.md)가 `space.access.changed`로 알린다. Mount 버전은 바뀌지 않는다.

## 공개 계약

다섯 이벤트의 [공개 계약](../../contracts/events/README.md#이벤트-목록)에 `aggregateVersion`과 `spacePublicId`를 담는다. [Realtime 소비자](consumer-groups.md#realtime-소비자)가 아래 신호로 바꾼다. (기본값 M2)

## 클라이언트 전달

Mount 변경은 한 사용자에게 온 알림이 아니라 Space 안의 상태 변경이다. 그래서 Notification으로 저장하지 않고 같은 SSE 스트림에 변경 신호를 보낸다. (기본값 M3)

```text
event: mounts.changed
data: {"spacePublicId":"01977b58-32aa-7c60-a17e-0840c6df1200"}
```

- 받는 사람은 그 Space의 소유자와 활성 멤버 중 SSE에 연결된 사용자다. MCP actor는 SSE를 쓰지 않는다.
- 신호에는 Mount PublicId를 넣지 않는다. 제한 Mount는 `MOUNT_VIEW`가 없는 사람에게 존재도 숨기기 때문이다. 클라이언트는 신호를 받으면 Mount 목록(MT-01)과 보고 있는 Mount 상세(MT-03)를 자기 권한으로 다시 조회하고, 404면 화면에서 뺀다. (기본값 M4)
- 신호에는 `id`를 붙이지 않는다. `Last-Event-ID`의 Notification cursor와 섞이지 않게 하려는 것이다. 연결이 끊겼다 다시 붙으면 클라이언트가 목록을 다시 조회한다.
- Realtime 소비자는 이벤트의 `spacePublicId`로 현재 소유자·활성 멤버 여부를 확인한다. Redis 재연결 시에는 마지막 위치부터 읽고 그 위치가 사라졌으면 `realtime.reset`을 보낸다. [Realtime 소비자](consumer-groups.md#realtime-소비자)

## 구현할 때 바꿀 코드

- Mount에 `AggregateRoot`를 적용하고 각 행위에서 이벤트를 남긴다.
- Mount를 개설하거나 변경할 때 이미 확인한 Space의 PublicId를 이벤트에 전달한다.
- [멤버십이 `LEFT`가 될 때 지우는 사용자 덮어쓰기](../../.llm/domains/mount.md#인가-규칙)는 아직 구현되지 않았다. 구현할 때 Mount마다 `SetOverwrite`를 빈 집합으로 호출해 `MountPermissionsChanged`를 남긴다. (기본값 M6)

## 기본값

2026-12-16에 모두 확정했다. M5(화면 갱신 신호의 소비 규칙)는 소비자 그룹을 정할 때 [Realtime 소비자](consumer-groups.md#realtime-소비자) 규칙으로 확정해 목록에서 뺐다.

| 기본값 | 내용 | 고르지 않은 대안 |
|---|---|---|
| M1 | 이벤트는 `MountCreated`, `MountUpdated`(이름·접근 범위), `MountArchived`, `MountReactivated`, `MountPermissionsChanged` 다섯 개이며 `SpacePublicId`를 싣는다. | 설정 변경을 `MountRenamed`와 `MountVisibilityChanged`로 나눈다. 덮어쓰기 대상의 종류와 PublicId를 담는다. 이 경우 Mount가 대상 PublicId를 알아야 한다. |
| M2 | 다섯 개 모두 공개 계약으로 등록하고 Outbox와 공용 Stream을 거쳐 API의 Realtime 소비자가 받는다. 소비자 그룹은 받지 않는다. | 커밋한 뒤 API 프로세스에서 바로 보낸다. Outbox를 거치지 않아 단순하지만 유즈케이스가 전달을 알아야 하고 다중 인스턴스에서 쓸 수 없다. |
| M3 | Notification으로 저장하지 않고 SSE 스트림에 `mounts.changed` 신호를 보낸다. | Notification으로 투영해 `notification.created`로 보낸다. 재연결 replay가 되지만 변경마다 멤버 수만큼 알림이 쌓이고 unread 수가 늘어난다. |
| M4 | 신호는 Space 단위이고 Mount PublicId를 넣지 않는다. 클라이언트가 다시 조회해 권한을 판단한다. | 수신자마다 유효 권한을 계산해 볼 수 있는 사람에게만 Mount PublicId를 담은 `mount.changed`를 보낸다. 권한을 잃은 사람을 찾으려면 변경 전 권한도 계산해야 한다. |
| M6 | 멤버십이 `LEFT`가 될 때 지우는 사용자 덮어쓰기도 Mount마다 `SetOverwrite`를 거쳐 기록한다. | 일괄 삭제하고 기록하지 않는다. 영향을 받는 사용자는 이미 Space를 떠났지만 Mount 버전과 덮어쓰기 목록이 어긋난다. |
