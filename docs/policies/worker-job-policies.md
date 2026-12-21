# Worker Job 처리 정책

**설계안.** [Worker 유즈케이스](../use-cases/worker-job-use-cases.md)가 호출할 판단 규칙이다. Core가 입력값으로 결과를 정하고, [저장소](../repositories/worker-job-repositories.md)가 갱신 시점의 점유 조건을 검사한다. Redis 명령, DB 조회, 운영 경보 전송은 실행기와 어댑터가 맡는다.

## 담당 그룹

`EventCatalog.AssignJob(eventType, message)`는 이벤트 이름, 발행 버전과 `payload.analysisType`으로 담당을 결정한다. 모든 그룹과 RP-64가 같은 규칙을 쓴다. 그룹의 활성 여부나 현재 스캔 설정은 배정에 영향을 주지 않는다.

| 입력 | 판정 | 수신한 그룹의 행동 |
|---|---|---|
| 이름 또는 유효한 EventId를 읽을 수 없음 | 식별 불가 | 해당 메시지만 ACK 보류·경보. 이력 생성과 DLQ 기록을 생략한다. |
| 이름이 카탈로그에 없음 | `Uncataloged` | 모든 그룹이 해당 건만 보류·경보한다. |
| 카탈로그에 있으나 Worker 구독 없음 | `NoJob` | 각 그룹이 이력 없이 ACK한다. |
| [알림 10종](../events/consumer-groups.md#알림-수신자) | `Execute(notification)` | 담당만 이력을 확인하고 나머지는 ACK한다. |
| `TrashOperationRequested` | `Execute(trash)` | 동일 |
| `FileCreated`·`MalwareScanDisabled` | `Execute(file-analysis)` | 동일 |
| `FileAnalysisPlanned` v1 · `MALWARE_SCAN` | `Execute(malware-scan)` | 동일 |
| `FileAnalysisPlanned` v1 · `METADATA`·`THUMBNAIL` | `Execute(metadata)` | 동일 |
| `FileAnalysisPlanned` 본문 해석 실패, 미지원 버전, 유형 누락·미등록·대소문자 불일치 | `Quarantine(file-analysis, JOB_SCHEMA_UNSUPPORTED)` | `file-analysis`만 실행 이력을 확보해 처리기 호출 없이 격리한다. 다른 그룹은 ACK한다. |

고정 그룹 이벤트는 이름만으로 담당을 정하고 본문 검증은 그 그룹이 한다. 분석 유형은 배정할 수 있지만 저장된 실행의 유형과 다르면 **배정받은 그룹**이 격리한다. 발행한 버전의 구독 규칙을 보존한다. 새 종류는 소비자 지원을 먼저 배포한다.

## 실행과 중복

| 상황 | 처리 | ACK |
|---|---|---|
| 그룹의 실행 자리 1개가 사용 중 | 다음 항목은 실행 순서를 기다린다. 아직 이력을 만들지 않는다. | 아직 판정하지 않음 |
| 같은 EventId·그룹의 이력 없음 | 알림은 잠금 안에서, 점유 그룹은 신규 등록 후 실행한다. | 결과 확정 뒤 |
| `PROCESSING`이며 `lease_expires_at > DB 시각` | 이번 중복 메시지만 건너뛰고 회차를 유지한다. | 보류 |
| `PROCESSING`이며 `lease_expires_at <= DB 시각` | RP-60에서 인계에 성공한 한 호출만 같은 JobId, 다음 회차로 실행한다. | 결과 확정 뒤 |
| `SUCCEEDED`·`DEAD` | 업무·DLQ 전송을 반복하지 않는다. | 즉시 |
| `FAILED` | 기존 FailureId로 DLQ 기록부터 재개한다. | `DEAD` 확인 뒤 |
| 갱신·확정 시 점유 상실 | `JOB_LEASE_LOST`로 기록하고 처리기를 취소한다. 늦은 결과는 폐기한다. | 보류 |

점유 상실은 처리기 예외 분류보다 우선한다. 같은 파일이라도 분석 이벤트가 다르면 각자 처리한다. 다른 작업의 유효한 점유를 이유로 그룹 전체를 멈추지 않는다.

## 실패와 연기

`JobFailurePolicy.CheckContract`는 처리기 누락을 먼저 검사한다. 누락은 `JOB_HANDLER_NOT_FOUND`, 해석 실패·지원 버전 밖·[EventCatalog.IsValid](../../src/CloudSharp.Core/Messaging/EventCatalog.cs) 실패는 `JOB_SCHEMA_UNSUPPORTED`다. **계약 검사에서 정한 코드는 그대로 확정한다.** 예를 들어 처리기가 없고 본문도 손상됐으면 `JOB_HANDLER_NOT_FOUND`로 격리한다. 아래 업무 오류 코드 선택을 다시 거치지 않는다.

`JobFailurePolicy.Classify`는 **업무 호출 결과**에 적용한다. 실행 이력 저장, DLQ 전송, ACK 자체의 실패는 커밋된 단계부터 복구한다.

| 입력 | 판정과 후속 동작 |
|---|---|
| `Succeeded` | `SUCCEEDED` 커밋 후 ACK. 업무 경보가 있으면 확정 뒤에만 보낸다. |
| `Result.Fail`의 어느 오류에든 `DEPENDENCY_UNAVAILABLE`이 있음, 또는 `Failed(DEPENDENCY_UNAVAILABLE)` | 일시 장애. 실패를 확정하지 않고 해당 그룹이 대기 후 재시도한다. |
| DB·Redis 가용성 장애, 시간 초과, 종료에 따른 취소 | 일시 장애. ACK·DLQ 없이 대기한다. 알려진 가용성 예외는 Infrastructure에서 판별한다. |
| 점유 방식의 `Deferred` | 처리기가 업무를 미뤘다. 갱신을 멈추고 이 항목만 보류한다. |
| 알림의 `Deferred`, 비어 있는 성공 결과, 분류되지 않은 처리기 예외 | `JOB_PROCESSING_FAILED`로 격리한다. |
| 나머지 `Result.Fail`·`Failed(code)` | 아래 기준으로 오류 코드를 골라 격리한다. |

- `TimeoutException`과 이를 내부 원인으로 가진 취소는 시간 초과다. 종료·점유 상실·시간 초과로 설명되지 않는 처리기 취소는 분류되지 않은 예외로 본다.
- `Failed(code)`의 코드 또는 `Result.Fail`의 `ErrorCode` 메타데이터 중 [ErrorCodes](../../src/CloudSharp.Core/Common/Errors/ErrorCodes.cs)에 정의된 100자 이내의 첫 유효 코드를 쓴다. `JOB_DUPLICATE`·`JOB_LEASE_LOST`는 관측용이고 `JOB_HANDLER_NOT_FOUND`는 계약 확인용이므로 후보에서 뺀다.
- 허용 코드가 없으면 `JOB_PROCESSING_FAILED`다. 실행 이력과 DLQ에 같은 코드를 남긴다. 예외 메시지, 원문 payload, 파일명과 개인정보는 결과 요약과 로그에 넣지 않는다.

## 업무 결과

**업무 실패를 정상적으로 저장한 경우 Job은 성공이다.** 예를 들어 TR-06이 실패 원인을 저장하고 반환하면 TR-08이 재시도 여부를 정한다. Worker가 이 요청을 DLQ로 보내면 업무 재시도까지 막힌다.

| 업무 결과 | Job 결과와 경보 |
|---|---|
| WK-02 수신자 없음 또는 알림 등록 성공 | `Succeeded` |
| TR-06 `COMPLETED`, 선행 작업 대기 `PENDING` | `Succeeded`. 대기 해제 시 새 요청이 온다. |
| TR-06 `FAILED` 저장 | `Succeeded`. 이번 호출에 `FailureCode`가 있으면 원인을 남긴다. `TRASH_RETRY_EXHAUSTED`는 Error, 나머지는 Warning으로 제안한다. |
| TR-06 `PROCESSING` | `Deferred`. 이전 도메인 점유가 남아 있거나 처리 중 점유를 잃었다. |
| TR-06 `RESOURCE_NOT_FOUND` | 정합성 오류로 확정 실패 |
| FA-01 계획 완료, 대상 없음, 이미 계획됨 | `Succeeded` |
| FA-02 대상 없음·이미 종료·다른 JobId가 처리 중·완료·부분 완료 | `Succeeded` |
| FA-02 `FAILED` 저장 | `Succeeded`. 이번 호출의 `OriginalErrorCode`가 있을 때만 아래 경보 기준을 적용한다. |
| FA-02 저장 유형 불일치, 결과 반영 경합 재시도 소진 | 각각 `JOB_SCHEMA_UNSUPPORTED`, `PRECONDITION_FAILED`로 확정 실패 |
| FA-04 중지 완료 | `Succeeded` |
| FA-04 `ANALYSIS_INVALID_STATE` | [스캔 중지 규칙](../use-cases/file-analysis-use-cases.md#스캔-중지-처리-fa-04)에 따라 일시적인 시계 오차가 확인되면 `Deferred`, 입력 오류면 확정 실패 |

FA-02의 [업무 실패 경보](../use-cases/file-analysis-use-cases.md#실패와-재시도)는 재시도 예약 시 Warning을 제안한다. 제공자 실패·시간 초과로 재시도가 소진되면 `ANALYSIS_RETRY_EXHAUSTED`와 원인을 Error로 남긴다. schema 오류·원본 누락은 Error, 미지원은 Information, 대상 사용 불가·스캔 중지는 별도 경보가 없다.

## 업무 복구

`JobDeliveryPolicy`는 RP-64가 읽은 최신 Outbox와 담당 실행 이력으로 상태를 정한다. TR-08·FA-03은 **`None`과 `Succeeded`에서만** 업무 조건을 다시 검사해 복구한다.

| 관찰값 | 전달 상태 | 후속 동작 |
|---|---|---|
| 대상·종류의 Outbox 행 없음 | `None` | 업무 복구 검토 |
| Outbox `DEAD` 또는 담당 실행 `FAILED`·`DEAD` | `Quarantined` | 자동 재요청 금지. 같은 분석 이벤트의 계약 위반 격리도 포함한다. |
| Outbox `PENDING`·`PROCESSING` | `Unpublished` | Relay에 맡긴다. |
| `PUBLISHED`이고 담당 실행 `PROCESSING` | `InFlight` | 점유가 만료됐어도 기존 메시지 인계에 맡긴다. |
| `PUBLISHED`이고 담당 실행 `SUCCEEDED` | `Succeeded` | 업무 복구 검토 |
| `PUBLISHED`이고 실행 이력 없음, 발행 후 경과 시간 ≤ 유예 | `InFlight` | 대기 |
| `PUBLISHED`이고 실행 이력 없음, 발행 후 경과 시간 > 유예 | `Suspected` | 원본 보존과 경보만 한다. 자동 대조·재발행·DLQ·업무 변경을 하지 않는다. |

판정 기준 시각은 `published_at`이다. `Suspected`는 조회 결과로만 사용한다. 이후 이력이 생기면 그 이력으로 다시 판정한다. 다른 그룹의 범위 밖 ACK는 업무 성공 이력이 아니다.

## 시작 검증과 테스트

- `JobRegistrationPolicy.Validate`는 활성 그룹의 `(그룹, 이벤트 종류)`별 처리기 누락·중복·담당 밖 등록을 거부한다. 알림 10개, 계획·스캔 중지 2개, 분석 실행 2개, 휴지통 1개로 전체 15개다. `file-analysis`의 분석 유형 격리에는 처리기가 없다.
- 분석 세 그룹은 함께 활성화한다. 모든 분석 유형은 정확히 한 실행 그룹에 배정한다. 활성 처리기는 이벤트 버전 1을 지원하고 `ContractVersion`은 1 이상이어야 한다. 실행 방식은 같은 그룹 안에서 동일하고 [그룹 설정](../adr/consumer-group-execution.md#8-그룹별-설정)과 일치해야 한다.
- Core 테스트는 각 표의 분기와 경계를 고정한다. 특히 유형별 담당 그룹 수, 잘못된 유형의 단일 격리, 복수 오류의 우선순위, 업무 실패와 처리 실패의 차이, 유예 시간과 정확히 같은 시점 및 직후를 검증한다. 경합과 커밋 이후 장애는 [저장소 검증](../repositories/worker-job-repositories.md#검증-기준)과 [Worker 통합 테스트](../adr/consumer-group-execution.md#그룹별-독립-처리와-복구)로 확인한다.
