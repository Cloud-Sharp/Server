# Outbox 이벤트 계약

[Outbox와 Worker 설계](../../docs/adr/outbox-worker.md)에 따라 도메인 이벤트를 명시적 계약으로 변환해 업무 데이터와 함께 저장한다. Relay는 공용 Stream에 발행하고 그룹별로 수신한다. 전송은 중복될 수 있다. 이 문서는 구현 기준이며 이벤트별 [JSON Schema](schemas)와 [예제](examples)는 별도로 작성한다.

## 이벤트 목록

첫 적용 범위의 공개 계약은 `eventVersion = 1`로 시작한다. 아래는 이벤트별로 전달할 최소 정보다. 별도 명시가 없으면 대상의 `aggregatePublicId`를 공통 필드에 넣는다. 타임스탬프는 UTC, 식별자는 UUID, 상태와 사유는 허용된 코드로 전달한다. 이벤트 시점의 값은 도메인이 기록하고 매퍼가 공개 필드만 선택한다. 도메인 쪽 record와 기록 조건은 [도메인 이벤트](../../docs/events/README.md)에 있다.

| 대상 | eventType | 발생 조건과 추가 정보 | 소비자 |
|---|---|---|---|
| File | `FileCreated` | 업로드 완료와 같은 트랜잭션에서 File 생성. | `file-analysis` (FA-01) |
| File | `FileRenamed`, `FileMoved` | 이름과 부모가 실제로 바뀐 항목별로 발행한다. 변경 후 `aggregateVersion`을 포함한다. | 없음 |
| Folder | `FolderCreated`, `FolderRenamed`, `FolderMoved` | 생성과 실제 변경만 기록한다. 변경 후 `aggregateVersion`을 포함한다. | 없음 |
| ShareLink | `ShareLinkCreated`, `ShareLinkUpdated`, `ShareLinkDisabled`, `ShareLinkActivated`, `ShareLinkExpired` | 링크 생성·정책 변경·상태 전이 후 `aggregateVersion`을 포함한다. | 없음 |
| ShareLink | `ShareLinkRevoked` | 폐기 후 `aggregateVersion`과 `reason`을 포함한다. 직접 폐기는 `DIRECT`, 대상 영구 삭제는 `TARGET_PURGED`다. | 없음 |
| TrashOperation | `TrashOperationRequested` | 생성·재시작·필요한 재전달에 작업 PublicId를 사용한다. | `trash` (TR-06) |
| TrashOperation | `TreeTrashed`, `TreeRestored`, `TreePurged` | 작업 완료 시 유형에 따라 한 건만 기록한다. 하위 항목별로 발행하지 않는다. | 없음 |
| TrashOperation | `TrashOperationFailed` | 작업 실패가 저장될 때 기록한다. `errorCode`에는 작업의 실패 코드를 넣는다. | 없음 |
| FileAnalysis | `FileAnalysisPlanned` | `analysisPublicId`와 `analysisType`을 전달한다. 예약 시각은 Outbox의 `available_at`에 둔다. | `file-analysis` (FA-02) |
| FileAnalysis | `FileAnalysisCompleted`, `FileAnalysisPartiallyCompleted`, `FileAnalysisFailed` | 실행별 종료 상태에 하나만 대응한다. `analysisPublicId`, `analysisType`과 부분 성공·실패 시 `errorCode`를 포함한다. | 없음 |
| File | `FileScanPassed`, `FileScanFailed`, `FileMalwareDetected` | 파일에 반영한 판정에 따라 한 건을 발행한다. 검사 생략과 판정 미반영은 제외한다. | `FileMalwareDetected`만 `notification` |
| File | `FileMalwareReleased` | 실제 해제 시 `releasedAt`을 전달한다. 관리자 입력 사유는 별도 감사에만 남긴다. | 없음 |
| Tag | `TagCreated`, `TagUpdated`, `TagDeleted` | 사용자·시스템 생성, 실제 이름·색상 변경, 삭제를 기록한다. 삭제로 인한 연결 정리는 삭제 한 건에 포함한다. 자동 태그 키만 지정하면 공개 변경 이벤트는 없다. | 없음 |
| Tag | `TagsMerged` | 원본 Tag를 대상으로 `targetTagPublicId`를 함께 기록한다. 원본 삭제나 개별 연결 변경을 중복 발행하지 않는다. | 없음 |
| File | `FileTagsChanged` | 사용자의 수동 교체 또는 시스템의 자동 연결로 태그 집합이 바뀐 파일마다 한 건을 기록한다. | 없음 |
| Mount | `MountCreated`, `MountUpdated`, `MountArchived`, `MountReactivated`, `MountPermissionsChanged` | 개설, 이름·접근 범위의 실제 변경, 보관·재활성화, 한 대상의 덮어쓰기 추가·교체·제거 후 `aggregateVersion`을 포함한다. | API의 Realtime 소비자가 SSE `mounts.changed` 신호로 바꾼다. 그룹은 없다. |
| 시스템 설정 | `MalwareScanDisabled` | 켜져 있던 바이러스 스캔을 끌 때 한 건을 기록한다. 대상이 없어 `aggregateType`·`aggregatePublicId`와 payload를 비운다. `occurredAt`이 끈 시각이다. | `file-analysis` (FA-04) |

소비자 열은 이벤트를 받아 처리하는 그룹이나 API의 Realtime 소비자다. 없음이면 받는 곳이 없어 모든 그룹이 읽고 바로 ACK한다. 그룹 구성은 [소비자 그룹](../../docs/events/consumer-groups.md)에 있다.

`aggregateVersion`은 payload의 업무 상태 버전이다. `eventVersion`은 메시지 스키마 버전으로 관리한다. `analysisPublicId`처럼 대상 ID를 payload에도 담는 경우 공통 필드와 같은 값이어야 한다. 파일 분석 계획의 트리거는 `FileCreated` 하나다. 업로드 완료 사실을 별도로 기록하더라도 같은 분석을 두 번 계획하지 않는다.

### 계약 변경

- 새 공개 이벤트는 이름, 버전, 발생 조건, 공개 필드, 소비자와 테스트 예제를 등록한다. 내부 전용 이벤트는 매핑에서 명시적으로 제외한다. 등록되지 않은 이벤트를 조용히 버리지 않는다.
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

각 그룹은 담당 이벤트 종류와 지원 버전을 등록한다. 그룹 구성과 담당 이벤트는 [소비자 그룹](../../docs/events/consumer-groups.md)에 있다. 구독을 변경할 때는 적용 시점과 이전 계약을 보존해 장애 복구 시 발행 당시의 담당 그룹을 확인할 수 있게 한다. 담당 범위 밖의 종류는 ACK한다. 담당 종류의 미지원 버전·잘못된 payload·누락된 처리기는 해당 그룹에서 바로 격리한다. 그룹은 `(eventId, consumerGroup)`마다 JobId 하나를 유지한다. Worker 인스턴스 이름과 Redis 메시지 ID는 중복 판정에 쓰지 않는다.

## DLQ 메시지

실패한 그룹의 작업을 공용 DLQ Stream에 기록한다. 아래는 `FileAnalysisPlanned`의 처리기가 누락된 예다. 실제 그룹 이름은 배포 환경에서 등록한 값을 사용한다.

```json
{
  "failureId": "019b0000-0000-7000-8000-000000000001",
  "consumerGroup": "file-analysis",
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

`event`는 Outbox에 보존된 원본 이벤트다. `sourceStreamId`는 실패를 처음 확인한 공용 Stream의 메시지 ID다. 실패 기록 후 DLQ 쓰기를 복구할 때 같은 `failureId`를 사용한다. 같은 실패가 여러 번 도착해도 운영 화면과 후속 수동 재시도는 한 건으로 취급한다. 원문 예외와 스택은 넣지 않는다.
