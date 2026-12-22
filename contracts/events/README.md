# Outbox 이벤트 계약

[Outbox와 Worker 설계](../../docs/adr/outbox-worker.md)에 따라 도메인 이벤트를 명시적 계약으로 변환해 업무 데이터와 함께 저장한다. Relay는 공용 Stream에 발행하고 그룹별로 수신한다. 전송은 중복될 수 있다. 이 문서는 구현 기준이며 이벤트별 [JSON Schema](schemas)와 [예제](examples)는 별도로 작성한다.

## 이벤트 목록

첫 적용 범위의 공개 계약은 `eventVersion = 1`로 시작한다. 아래는 이벤트별로 전달할 최소 정보다. 별도 명시가 없으면 대상의 `aggregatePublicId`를 공통 필드에 넣는다. 타임스탬프는 UTC, 식별자는 UUID, 상태와 사유는 허용된 코드로 전달한다. 이벤트 시점의 값은 도메인이 기록하고 매퍼가 공개 필드만 선택한다. 도메인 쪽 record와 기록 조건은 [도메인 이벤트](../../docs/events/README.md)에 있다.

[EventCatalog](../../src/CloudSharp.Core/Messaging/EventCatalog.cs)가 공개 타입과 소비자를 등록한다. 공용 Redis Stream `cloudsharp:events`의 `event` 필드는 아래 [공용 이벤트](#공용-이벤트)의 JSON이다. `?`는 값이 없을 때 생략하는 필드다. 그 밖의 필드는 해당 행에서 필수다. Realtime 열의 신호 이름은 API가 만들어 보내는 SSE 이름이다.

| 대상 | eventType | payload 필드 | 소비자 |
|---|---|---|---|
| File | `FileCreated` | `aggregateVersion`, `spacePublicId`, `mountPublicId` | `file-analysis` + Realtime `contents.changed` |
| File | `FileRenamed`, `FileMoved`, `FileTagsChanged` | `aggregateVersion`, `spacePublicId`, `mountPublicId` | Realtime `contents.changed` |
| File | `FileScanPassed` | `aggregateVersion`, `spacePublicId`, `mountPublicId` | Realtime `file.scan.changed` |
| File | `FileScanFailed` | `aggregateVersion`, `spacePublicId`, `mountPublicId` | `notification` + Realtime `file.scan.changed` |
| File | `FileMalwareDetected` | `aggregateVersion`, `spacePublicId`, `mountPublicId`, `uploaderPublicId` | `notification` + Realtime `file.scan.changed` |
| File | `FileMalwareReleased` | `aggregateVersion`, `spacePublicId`, `mountPublicId`, `uploaderPublicId`, `releasedAt` | `notification` + Realtime `file.scan.changed` |
| Folder | `FolderCreated`, `FolderRenamed`, `FolderMoved` | `aggregateVersion`, `spacePublicId`, `mountPublicId` | Realtime `contents.changed` |
| FileAnalysis | `FileAnalysisPlanned` | `analysisPublicId`, `analysisType` | `malware-scan` 또는 `metadata` |
| FileAnalysis | `FileAnalysisCompleted` | `analysisPublicId`, `spacePublicId`, `mountPublicId`, `filePublicId`, `analysisType` | Realtime `file.analysis.changed` |
| FileAnalysis | `FileAnalysisPartiallyCompleted`, `FileAnalysisFailed` | `analysisPublicId`, `spacePublicId`, `mountPublicId`, `filePublicId`, `analysisType`, `errorCode` | Realtime `file.analysis.changed` |
| Tag | `TagCreated`, `TagUpdated`, `TagDeleted` | `aggregateVersion`, `spacePublicId` | Realtime `tags.changed` |
| Tag | `TagsMerged` | `aggregateVersion`, `spacePublicId`, `targetTagPublicId` | Realtime `tags.changed` |
| TrashOperation | `TrashOperationRequested` | 없음 | `trash` |
| TrashOperation | `TreeTrashed`, `TreeRestored` | `spacePublicId`, `mountPublicId` | Realtime `contents.changed` · `trash.changed` |
| TrashOperation | `TreePurged` | `spacePublicId`, `mountPublicId`, `requesterPublicId?` | `notification` + Realtime `contents.changed` · `trash.changed` |
| TrashOperation | `TrashOperationFailed` | `spacePublicId`, `mountPublicId`, `requesterPublicId?`, `errorCode` | `notification` + Realtime `trash.changed` |
| Mount | `MountCreated`, `MountUpdated`, `MountArchived`, `MountReactivated`, `MountPermissionsChanged` | `aggregateVersion`, `spacePublicId` | Realtime `mounts.changed` |
| ShareLink | `ShareLinkCreated`, `ShareLinkUpdated`, `ShareLinkDisabled`, `ShareLinkActivated`, `ShareLinkExpired` | `aggregateVersion`, `spacePublicId`, `mountPublicId` | Realtime `share-links.changed` |
| ShareLink | `ShareLinkRevoked` | `aggregateVersion`, `spacePublicId`, `mountPublicId`, `reason` | Realtime `share-links.changed` |
| 시스템 설정 | `MalwareScanDisabled` | 없음 | `file-analysis` |
| Space | `SpaceArchived`, `SpaceReactivated` | `aggregateVersion` | Realtime `space.access.changed` |
| Space | `SpaceDeletionStarted` | `aggregateVersion` | `notification` + Realtime `space.access.changed` |
| Space | `SpaceOwnershipTransferred` | `aggregateVersion`, `previousOwnerPublicId`, `newOwnerPublicId` | `notification` + Realtime `space.access.changed` |
| SpaceRole | `SpaceRolePermissionsChanged`, `SpaceRoleDeleted` | `aggregateVersion`, `spacePublicId` | Realtime `space.access.changed` |
| SpaceMembership | `SpaceMemberJoined`, `SpaceMemberActivated`, `SpaceMemberLeft`, `SpaceMemberRemoved` | `aggregateVersion`, `spacePublicId`, `userPublicId` | Realtime `space.access.changed` |
| SpaceMembership | `SpaceMemberRolesReplaced`, `SpaceMemberSuspended` | `aggregateVersion`, `spacePublicId`, `userPublicId` | `notification` + Realtime `space.access.changed` |
| SpaceInvite | `SpaceInviteAccepted` | `aggregateVersion`, `spacePublicId`, `inviterPublicId` | `notification` |

공개 이벤트마다 하나 이상의 소비자가 있다. 소비자가 없는 타입은 [`InternalOnly`](../../src/CloudSharp.Core/Domain/Common/Event/InternalOnlyAttribute.cs)로 표시해 Outbox 적재 전에 제외한다. 담당하지 않는 그룹의 ACK와 발행 제외를 구분한다. 수신자와 조건은 [소비자 그룹](../../docs/events/consumer-groups.md)에 있다.

- 파일·폴더 이동은 Mount 단위로 재조회한다. Mount·접근 변경 신호에는 Space 식별자만 보낸다. 멤버십의 `userPublicId`와 알림 수신자 식별자는 화면으로 전달하지 않는다.
- `ShareLinkRevoked.reason`은 `DIRECT` 또는 `TARGET_PURGED`다. `FileMalwareReleased.releasedAt`은 `occurredAt`과 같다. `FileAnalysisPlanned.available_at`은 Outbox에서만 관리한다. `MalwareScanDisabled`는 대상이 없고 payload가 빈 객체다.

`aggregateVersion`은 payload의 업무 상태 버전이다. `eventVersion`은 메시지 스키마 버전으로 관리한다. `analysisPublicId`처럼 대상 ID를 payload에도 담는 경우 공통 필드와 같은 값이어야 한다. 파일 분석 계획의 트리거는 `FileCreated` 하나다. 업로드 완료 사실을 별도로 기록하더라도 같은 분석을 두 번 계획하지 않는다.

### 계약 변경

- 새 공개 이벤트는 이름, 버전, 발생 조건, 공개 필드, 소비자와 테스트 예제를 등록한다. 내부 전용 이벤트는 `[InternalOnly]`로 명시적으로 제외한다. 등록되지 않은 이벤트를 조용히 버리지 않는다.
- 선택 필드를 추가할 때는 기존 소비자가 처리할 수 있는지 검증한다. 필수 필드의 의미·형식이 바뀌면 버전을 올린다. 소비자가 새 버전을 지원한 뒤 생산자를 전환한다.
- Relay는 저장 당시의 이름·버전·본문을 그대로 보낸다. 미해결 DLQ와 재전달 가능한 이벤트의 이전 버전을 해석할 수 있도록 계약을 보존한다.

## 공용 이벤트

| 필드 | 의미 |
|---|---|
| `eventId` | 원본 UUIDv7. 재발행해도 유지한다. |
| `eventType`, `eventVersion` | 이벤트 이름과 양의 정수 스키마 버전 |
| `occurredAt` | 업무 이벤트가 발생한 UTC 시각 |
| `aggregateType`, `aggregatePublicId` | 대상이 있는 경우의 종류와 외부 식별자 |
| `headers` | 허용된 추적 정보. 요청에서 시작한 경우 `correlationId`를 전달한다. |
| `payload` | 이벤트 종류와 버전별로 검증한 JSON 객체 |

`available_at`은 Relay가 발행할 수 있는 가장 이른 시각이다. `jobId`와 `consumerGroup`은 소비자가 처리 이력을 만들 때 정한다. 내부 숫자 ID, 토큰과 그 해시, 비밀번호, 쿠키, 원본 요청, 저장소 키는 헤더와 본문에 넣지 않는다.

각 그룹은 담당 이벤트 종류와 지원 버전을 등록한다. 그룹 구성과 담당 이벤트는 [소비자 그룹](../../docs/events/consumer-groups.md)에 있다. 구독을 변경할 때는 적용 시점과 이전 계약을 보존해 장애 복구 시 발행 당시의 담당 그룹을 확인할 수 있게 한다. 카탈로그에서 담당 범위 밖임을 확인하면 ACK한다. 미등록 종류와 식별 불가 항목은 보류하고 경보한다. `FileAnalysisPlanned` v1은 `MALWARE_SCAN`이면 `malware-scan`, `METADATA`·`THUMBNAIL`이면 `metadata`가 담당한다. 해석할 수 없는 버전과 유형은 `file-analysis`가 격리한다. 담당 종류의 미지원 버전·잘못된 payload·누락된 처리기는 해당 그룹에서 바로 격리한다. 그룹은 `(eventId, consumerGroup)`마다 JobId 하나를 유지한다. Worker 인스턴스 이름과 Redis 메시지 ID는 중복 판정에 쓰지 않는다.

## DLQ 메시지

실패한 그룹의 작업을 공용 DLQ Stream에 기록한다. 아래는 `FileAnalysisPlanned`의 처리기가 누락된 예다. 실제 그룹 이름은 배포 환경에서 등록한 값을 사용한다.

```json
{
  "failureId": "019b0000-0000-7000-8000-000000000001",
  "consumerGroup": "metadata",
  "jobId": "019b0000-0000-7000-8000-000000000002",
  "sourceStreamId": "1797379200000-0",
  "failedAt": "2026-12-16T00:00:04Z",
  "errorCode": "JOB_HANDLER_NOT_FOUND",
  "event": {
    "eventId": "019b0000-0000-7000-8000-000000000003",
    "eventType": "FileAnalysisPlanned",
    "eventVersion": 1,
    "occurredAt": "2026-12-16T00:00:00Z",
    "aggregateType": "FileAnalysis",
    "aggregatePublicId": "019b0000-0000-7000-8000-000000000004",
    "headers": {},
    "payload": {
      "analysisPublicId": "019b0000-0000-7000-8000-000000000004",
      "analysisType": "METADATA"
    }
  }
}
```

`event`는 Outbox에 보존된 원본 이벤트다. `sourceStreamId`는 실패를 처음 확인한 공용 Stream의 메시지 ID다. 실패 기록 후 DLQ 쓰기를 복구할 때 같은 `failureId`를 사용한다. 같은 실패가 여러 번 도착해도 운영 화면과 후속 수동 재시도는 한 건으로 취급한다. 처리기가 반환한 허용 코드가 없으면 `JOB_PROCESSING_FAILED`를 사용한다. 원문 예외와 스택은 넣지 않는다.
