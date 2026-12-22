# 소비자 그룹

공용 Redis Stream의 이벤트를 누가 읽고 무엇을 하는지 정한다. 중복 방지, 장애 복구, DLQ 격리는 [Outbox와 Worker 설계](../adr/outbox-worker.md#전달-흐름)를 따른다. 이벤트 이름과 payload는 [이벤트 계약](../../contracts/events/README.md#이벤트-목록)에, 도메인이 언제 무엇을 기록하는지는 [도메인 이벤트](README.md)에 있다.

[EventCatalog](../../src/CloudSharp.Core/Messaging/EventCatalog.cs)는 공개 이벤트 49종을 분류한다. 45종은 API 화면 갱신, 10종은 영속 알림에 쓰인다. 일부 이벤트는 양쪽에서 읽는다. [소비자가 없는 이벤트](README.md#발행-제외)는 `[InternalOnly]`로 명시해 Outbox에서 제외한다.

## 구성

```text
공용 Redis Stream
├── file-analysis 그룹 (Worker, 계획·중지)
├── malware-scan 그룹 (Worker, 검사)
├── metadata 그룹 (Worker, 메타데이터·썸네일)
├── trash 그룹 (Worker)
├── notification 그룹 (Worker)
└── Realtime 소비자 (API, XREAD, 그룹 아님) → SSE Connection Manager

DLQ Stream: 그룹별 실패를 보관한다. 자동으로 소비하지 않는다.
```

## 그룹

그룹 이름은 실행 이력의 `consumer_group`과 DLQ 메시지에 남는 고정된 논리 이름이다. 각 그룹은 공용 Stream의 이벤트를 읽고 카탈로그에서 담당 범위 밖으로 확인한 종류는 바로 ACK한다.

통합 Worker의 [공통 실행기](../adr/consumer-group-execution.md#카탈로그에-없는-이벤트)는 이벤트 종류가 미등록이거나 종류와 EventId 중 하나라도 식별할 수 없으면 해당 메시지의 ACK를 보류하고 경보한다. 다른 항목은 계속 처리한다. 새 종류는 모든 소비자가 인식하는 버전을 먼저 배포한 뒤 발행을 시작한다.

| 그룹 | 담당 이벤트 | 실행하는 유즈케이스 |
|---|---|---|
| `file-analysis` | `FileCreated` | FA-01 분석 계획 |
| `malware-scan` | `FileAnalysisPlanned` · `MALWARE_SCAN` | FA-02 검사와 판정 반영(FL-04) |
| `metadata` | `FileAnalysisPlanned` · `METADATA` 또는 `THUMBNAIL` | FA-02 분석 실행과 자동 태그(TG-08) 또는 썸네일 생성 |
| `file-analysis` | `MalwareScanDisabled` | FA-04 스캔 중지 처리. `occurredAt`을 끈 시각으로 쓴다. 이벤트를 남길 시스템 설정 도메인은 아직 없다. [시스템 설정 이벤트](system-settings-events.md) |
| `trash` | `TrashOperationRequested` | TR-06 작업 처리. 대상 영구 삭제에 따른 공유 링크 폐기(SH-13)를 포함한다. |
| `notification` | 아래 [알림 수신자](#알림-수신자) 표의 10종 | 사용자별 Notification을 PostgreSQL에 저장한다. |

- 다섯 그룹의 처리기는 모두 연결했다. 휴지통과 분석 그룹은 저장소와 분석 어댑터가 [등록되면](../adr/consumer-group-execution.md#활성화-조건) 열리며, 어댑터가 없는 지금은 `--worker`가 `notification`만 연다.
- `FileAnalysisPlanned`의 유형이나 버전을 해석할 수 없으면 `file-analysis`만 격리한다.
- 각 그룹의 업무 처리는 독립적이다. 화면 갱신만 필요한 이벤트를 위해 Worker 그룹을 만들지 않는다.

## 알림 수신자

| 원천 이벤트 | 알림 유형 | 수신자와 조건 |
|---|---|---|
| `FileScanFailed` | `FILE_SCAN_FAILED` | 시스템 관리자. 파일 검사 판정이 실패로 확정될 때 |
| `FileMalwareDetected` | `FILE_MALWARE_DETECTED` | 업로더, Space 소유자·활성 Admin, 시스템 관리자 |
| `FileMalwareReleased` | `FILE_MALWARE_RELEASED` | 업로더 |
| `TreePurged` | `TREE_PURGED` | 영구 삭제 요청자 |
| `TrashOperationFailed` | `TRASH_OPERATION_FAILED` | `TRASH_RETRY_EXHAUSTED`일 때만 요청자 |
| `SpaceDeletionStarted` | `SPACE_DELETION_STARTED` | Space 소유자와 활성 멤버 |
| `SpaceOwnershipTransferred` | `SPACE_OWNERSHIP_TRANSFERRED` | 이전 소유자와 새 소유자 |
| `SpaceMemberRolesReplaced` | `SPACE_MEMBER_ROLES_REPLACED` | 변경 대상 멤버 |
| `SpaceMemberSuspended` | `SPACE_MEMBER_SUSPENDED` | 정지된 멤버 |
| `SpaceInviteAccepted` | `SPACE_INVITE_ACCEPTED` | 초대자 |

[알림 처리기](../../src/CloudSharp.Core/UseCases/Notifications/NotificationProjection.cs)는 활성 사용자에게만 저장한다. 같은 사용자가 여러 조건에 해당하거나 이벤트가 중복 전달돼도 `(recipient_user_id, source_event_id, type)`마다 한 건이다. 요청자가 없는 자동 영구 삭제와 중간 실패는 개인 알림 없이 처리한다. `FileCreated`와 `FileAnalysisCompleted`도 개인 알림을 만들지 않는다.

## Realtime 소비자

[API의 RealtimeHub](../../src/CloudSharp.Api/Realtime/RealtimeHub.cs)가 SSE 연결이 있는 동안 공용 Stream을 한 번씩 읽는다. 그룹, 실행 이력, ACK, pending, DLQ는 없다. [RealtimePolicy](../../src/CloudSharp.Core/Messaging/RealtimePolicy.cs)가 연결마다 전송 직전 현재 권한을 평가한다.

| 원천 이벤트 | SSE 신호 | 다시 조회할 범위 |
|---|---|---|
| `FileCreated`, `FileRenamed`, `FileMoved`, `FileTagsChanged`, `FolderCreated`, `FolderRenamed`, `FolderMoved` | `contents.changed` | Mount 안의 목록 |
| `FileScanPassed`, `FileScanFailed`, `FileMalwareDetected`, `FileMalwareReleased` | `file.scan.changed` | 해당 파일의 검사 상태 |
| `FileAnalysisCompleted`, `FileAnalysisPartiallyCompleted`, `FileAnalysisFailed` | `file.analysis.changed` | 해당 파일의 분석 결과 |
| `TreeTrashed`, `TreeRestored`, `TreePurged` | `contents.changed`, `trash.changed` | Mount 안의 목록과 휴지통 |
| `TrashOperationFailed` | `trash.changed` | 휴지통 작업 상태 |
| `MountCreated`, `MountUpdated`, `MountArchived`, `MountReactivated`, `MountPermissionsChanged` | `mounts.changed` | Space의 Mount 목록과 현재 Mount 상세 |
| `TagCreated`, `TagUpdated`, `TagDeleted`, `TagsMerged` | `tags.changed` | Space 태그와 표시 중인 파일의 태그 |
| `ShareLinkCreated`, `ShareLinkUpdated`, `ShareLinkDisabled`, `ShareLinkActivated`, `ShareLinkExpired`, `ShareLinkRevoked` | `share-links.changed` | 해당 Mount의 공유 링크 목록 |
| `SpaceArchived`, `SpaceReactivated`, `SpaceDeletionStarted`, `SpaceOwnershipTransferred`, `SpaceRolePermissionsChanged`, `SpaceRoleDeleted` | `space.access.changed` | Space와 Mount의 접근 권한 |
| `SpaceMemberJoined`, `SpaceMemberActivated`, `SpaceMemberLeft`, `SpaceMemberRemoved`, `SpaceMemberRolesReplaced`, `SpaceMemberSuspended` | `space.access.changed` | 해당 사용자의 Space 목록과 접근 권한 |

- 모든 신호에 `spacePublicId`가 있다. Mount 내부 신호는 `mountPublicId`도 포함하고 `MOUNT_VIEW`와 `FILES_READ`를 검사한다. 파일 분석·검사는 `filePublicId`도 보낸다. 공유 링크는 `SHARES_VIEW`, 태그는 `SPACE_VIEW`를 확인한다.
- `mounts.changed`와 Space·역할 변경은 소유자와 활성 멤버에게 Space 식별자만 보낸다. 제한된 Mount의 존재를 노출하지 않는다. 멤버십 변경은 정지·제거된 당사자도 화면을 비울 수 있게 `userPublicId`가 일치하는 연결에만 Space 식별자를 보낸다. [Space 접근과 초대](space-access-events.md)
- 처음 연결할 때 현재 끝 위치를 확보한 뒤 `XREAD`로 그 다음부터 읽는다. **Redis만 단절**되면 마지막으로 읽은 Stream ID를 메모리에 유지한다. 세션 재검증이 불가능한 동안에는 전송을 보류한다. 복구하면 마지막 ID 이후부터 이어 읽는다. trim·키 삭제 등으로 기준점이 사라졌으면 현재 끝으로 이동하고 연결마다 `realtime.reset`을 보내 화면을 다시 조회하게 한다.
- API 재시작, 연결 종료 또는 대기열 초과 시 클라이언트가 SSE를 다시 열고 화면을 재조회한다. 화면 신호와 `realtime.reset`에는 `id`가 없다. 알림용 `Last-Event-ID`로 화면 신호를 재생하지 않는다.

## 알림 전송

- [Worker 프로세스](../../src/CloudSharp.Api/Workers/README.md)에서 Relay와 알림 소비자가 독립적으로 실행된다. 알림 소비자는 `notification` 그룹을 읽어 Notification과 실행 성공을 PostgreSQL에 함께 저장한다. [Stream과 DLQ 처리](../../src/CloudSharp.Infrastructure/Messaging/RedisStreams/README.md)
- [SSE 엔드포인트](../../src/CloudSharp.Api/Realtime/EventStreamEndpoint.cs)는 연결된 사용자의 만료 전 알림을 기본 2초마다 ID 순으로 조회한다. `notification.created`만 사용자별로 보호된 `id`를 가진다. 재연결하면 같은 조회로 `Last-Event-ID` 이후를 보충한다. 잘못된 커서, 타인의 커서 또는 보존 범위를 벗어난 커서에는 `stream.reset`을 보내고 보존된 알림부터 시작한다.
- 지연을 줄여야 하면 PostgreSQL `LISTEN/NOTIFY`로 같은 조회를 바로 깨운다. Redis Pub/Sub 중계는 두지 않는다.

## 감사

감사는 소비자 그룹을 거치지 않는다. 유즈케이스가 업무 변경과 같은 트랜잭션에서 `audit_events`에 직접 저장하고 저장하지 못하면 변경을 롤백한다. 로그인 실패·권한 거부·요청 제한처럼 업무 트랜잭션이 없는 감사는 별도 트랜잭션으로 저장하고 실패하면 운영 경보를 보낸다. [관리자 우회 감사](../decisions/api-admin-bypass-audit.md) · [AuditEvent 설계](../../.llm/domains/audit-event.md)

## 그룹이 아닌 작업

아래 작업은 Stream을 읽지 않고 Worker 실행 모드에서 반복해서 돈다. 작업이 이벤트를 남기면 그 이벤트는 위 그룹이 처리한다.

| 작업 | 하는 일 |
|---|---|
| Outbox Relay | 발행할 수 있는 `PENDING` 행을 선점해 공용 Stream에 발행한다. |
| FA-03 실행 복구 | 담당 그룹의 전달 상태를 확인한 뒤 재전달·시간 초과·재계획을 결정한다. [`Suspected`](../adr/consumer-group-execution.md#suspected-경보)는 경보만 보낸다. |
| TR-07 보존 기간 만료 영구 삭제 | 보존 기간이 지난 루트의 PURGE 작업을 만든다. `TrashOperationRequested`를 거쳐 `trash` 그룹이 처리한다. |
| TR-08 작업 재시도·복구 | `trash` 그룹의 전달 상태를 확인한 뒤 업무 재시도와 재전달을 결정한다. `Suspected`는 경보만 보낸다. |
| SH-12 공유 링크 만료 | 만료 시각이 지난 링크를 `EXPIRED`로 바꾼다. |
| TR-09, SH-14 정리 | 영구 삭제된 항목, 끝난 휴지통 작업과 끝난 공유 링크를 지운다. |
| Space 삭제 완료 | `DELETING` Space를 찾아 종속 리소스를 정리하고 사용량과 예약량이 0이면 `DELETED`로 바꾼다. 이벤트와 그룹을 두지 않는다. |
| 업로드 만료 정리 | 만료된 업로드와 예약 용량을 정리한다. |
| 보존 정리 | 만료된 알림과 보존 기간이 지난 완료 건의 Outbox 행·실행 이력을 지운다. `Suspected` 등 미해결 원본은 보존한다. |
| Reconciliation | DB 상태와 저장소 객체가 어긋난 곳을 찾는다. |

TR-08과 FA-03은 다시 요청하기 전에 해당 그룹의 실행 이력과 DLQ를 확인해 격리된 작업을 우회하지 않는다. [업무 재시도와의 경계](../adr/outbox-worker.md#업무-재시도와의-경계)
