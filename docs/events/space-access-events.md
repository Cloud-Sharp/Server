# Space 접근과 초대 이벤트

[공통 규칙](README.md#공통-규칙)에 따라 실제 상태 변화가 성공할 때만 기록한다. Mount가 그대로여도 Space 상태·역할·멤버십으로 유효 권한이 바뀐다. 아직 볼 수 있는 Mount만 다시 조회하면 권한을 잃은 화면이 남을 수 있다.

| 이벤트 | 기록 조건 | 추가 정보 | 소비자 |
|---|---|---|---|
| `SpaceArchived` | Space 보관 | 없음 | Realtime `space.access.changed` |
| `SpaceReactivated` | 보관한 Space 재활성화 | 없음 | Realtime `space.access.changed` |
| `SpaceDeletionStarted` | Space 삭제 시작 | 없음 | `notification` + Realtime `space.access.changed` |
| `SpaceOwnershipTransferred` | 소유권 이전 | `PreviousOwnerPublicId`, `NewOwnerPublicId` | `notification` + Realtime `space.access.changed` |
| `SpaceRolePermissionsChanged` | 역할의 권한 집합 변경 | `SpacePublicId` | Realtime `space.access.changed` |
| `SpaceRoleDeleted` | 역할 삭제 | `SpacePublicId` | Realtime `space.access.changed` |
| `SpaceMemberJoined` | 가입 또는 재가입 | `SpacePublicId`, `UserPublicId` | Realtime `space.access.changed` |
| `SpaceMemberActivated` | 정지 해제 | `SpacePublicId`, `UserPublicId` | Realtime `space.access.changed` |
| `SpaceMemberLeft` | 탈퇴 | `SpacePublicId`, `UserPublicId` | Realtime `space.access.changed` |
| `SpaceMemberRemoved` | 멤버 제거 | `SpacePublicId`, `UserPublicId` | Realtime `space.access.changed` |
| `SpaceMemberRolesReplaced` | 역할 집합 교체 | `SpacePublicId`, `UserPublicId` | `notification` + Realtime `space.access.changed` |
| `SpaceMemberSuspended` | 멤버 정지 | `SpacePublicId`, `UserPublicId` | `notification` + Realtime `space.access.changed` |
| `SpaceInviteAccepted` | 초대 수락 | `SpacePublicId`, `InviterPublicId` | `notification` |

## 식별자와 전송 범위

- [Space](../../src/CloudSharp.Core/Domain/Spaces/Event)는 공통 `aggregatePublicId`가 Space다. [역할과 멤버십](../../src/CloudSharp.Core/Domain/Memberships/Event)은 해당 역할 또는 멤버십이 대상이므로 `spacePublicId`를 추가한다. 세 종류 모두 변경 후 버전을 싣는다.
- Space와 역할 변경은 소유자·활성 멤버에게 보낸다. 삭제 시작 시에는 삭제 중인 Space도 확인한다. 멤버십 변경은 `userPublicId`에 해당하는 사용자의 모든 연결에 보낸다. 정지·탈퇴·제거 후의 기존 연결도 포함한다.
- `space.access.changed`에는 `spacePublicId`만 보낸다. 클라이언트는 Space 목록과 현재 보고 있는 Space·Mount의 권한을 다시 조회한다. 접근이 사라진 화면과 캐시는 닫거나 비운다.
- [초대 수락](../../src/CloudSharp.Core/Domain/Invites/Event/SpaceInviteAccepted.cs)은 초대한 사람에게 알림만 저장한다. 가입자의 화면 갱신은 같은 업무의 멤버십 전이가 담당한다. 초대 링크 발급 시에는 특정 수신자가 정해져 있지 않다.
- 소유권 이전, 삭제 시작, 역할 교체, 정지도 [알림 수신자](consumer-groups.md#알림-수신자) 규칙을 적용한다. 역할 이름만 변경하거나 권한 집합이 같을 때는 접근 변경 이벤트를 남기지 않는다.
