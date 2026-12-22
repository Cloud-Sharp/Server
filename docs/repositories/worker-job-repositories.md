# Worker Job Repository

**RP-58~67.** 한 이벤트를 같은 그룹이 여러 번 받아도 업무 결과를 한 번만 반영하고, 실패로 격리한 작업을 복구 과정에서 다시 요청하지 않도록 하는 저장소 계약이다. [Worker 유즈케이스](../use-cases/worker-job-use-cases.md) · [처리 정책](../policies/worker-job-policies.md) · [공통 저장 계약](persistence-repositories.md#공통-계약)

[ADR 결정 6](../adr/consumer-group-execution.md#설계-결정)에 따라 계약은 `CloudSharp.Core/Abstractions/Persistence/Workers`에, PostgreSQL 구현체는 `CloudSharp.Infrastructure/Persistence/Repositories/Workers`에 둔다.

| 계약 | Core에서 호출하는 곳 | Infrastructure 구현체 |
|---|---|---|
| `IJobExecutionRepository` (RP-58~63) | WK-01 실행, WK-03 점유 갱신, WK-04 격리 완료 | `JobExecutionRepository` |
| `IJobDeliveryStatusReader` (RP-64) | TR-06의 대기 해제와 TR-08·FA-03의 복구 전 확인 | `JobDeliveryStatusReader` |

두 구현체는 `internal sealed`로 두고 scoped 수명으로 등록한다. 복구 대상 잠금(RP-65~67)은 기존 업무 조회 포트를 확장한다. WK-02는 기존 [INotificationStore.StageAsync](../../src/CloudSharp.Core/UseCases/Notifications/NotificationProjection.cs)를 사용한다. `ConsumerGroupRunner`는 Core 유즈케이스만 호출한다.

현재 [Core 실행 이력 계약](../../src/CloudSharp.Core/Abstractions/Persistence/Workers/IJobExecutionRepository.cs)과 [WorkerJobExecution](../../src/CloudSharp.Core/Domain/Workers/WorkerJobExecution.cs)이 있다. [NotificationJob](../../src/CloudSharp.Infrastructure/Notifications/NotificationJob.cs)의 알림 전용 경로는 유지한다. PostgreSQL 공통 구현체 [JobExecutionRepository](../../src/CloudSharp.Infrastructure/Persistence/Repositories/Workers/JobExecutionRepository.cs)가 RP-58~63을 구현하고 scoped로 등록된다. [JobDeliveryStatusReader](../../src/CloudSharp.Infrastructure/Persistence/Repositories/Workers/JobDeliveryStatusReader.cs)가 RP-64를, [TrashMaintenanceReader](../../src/CloudSharp.Infrastructure/Persistence/Repositories/Trash/TrashMaintenanceReader.cs)와 [FileAnalysisReader](../../src/CloudSharp.Infrastructure/Persistence/Repositories/FileAnalyses/FileAnalysisReader.cs)가 RP-65~67을 구현한다.

## 유즈케이스별 호출 순서

| 호출 경로 | 트랜잭션과 저장 순서 |
|---|---|
| WK-01 → WK-02 알림 | 한 트랜잭션에서 RP-58 잠금 조회 → 이력이 없으면 WK-02가 알림 등록 → RP-59 성공 등록 → UnitOfWork 저장 → 커밋. 확정 실패는 롤백 후 새 트랜잭션에서 RP-58 재검사 → 이력이 없을 때만 RP-59 실패 등록·저장 |
| WK-01 → TR-06·FA-01·02·04 | RP-58 조회 → 정책이 신규 등록·인계를 허용하면 RP-60 커밋 → 처리기 호출 → 갱신 종료 확인 → RP-58로 이력 갱신 → RP-62 커밋. 업무는 자체 트랜잭션을 사용한다. |
| WK-03 점유 갱신 | 처리기와 다른 scope의 짧은 트랜잭션에서 RP-61. 커밋 확인 뒤에만 Redis 유휴 시간을 갱신한다. |
| WK-04 격리 완료 | WK-01이 반환한 실패를 Redis에 전송한 뒤 RP-58 → RP-63. 경쟁으로 0행이면 RP-58 재확인. |
| TR-06 대기 해제 | 선행 작업 완료 트랜잭션에서 RP-71로 대기 작업 잠금 → 각 작업의 RP-64 → Core가 허용한 재요청만 저장 |
| TR-08·FA-03 | 후보마다 별도 트랜잭션에서 RP-65·66·67 중 하나 → 현재 업무 상태 재검사 → RP-64 → Core의 복구 판정 → 허용된 업무 변경·이벤트 저장 |

## 실행 이력 저장소

키는 `(SourceEventId, ConsumerGroup)`이다. 첫 실행에서 UUIDv7 `JobId`를 발급하고, 재수신과 인계 때 유지한다. 물리적으로 두 번 발행된 메시지의 Stream ID가 달라도 같은 키를 쓴다. `Attempt`는 점유 회차이며 업무 재시도 횟수와 분리한다.

### Core 인터페이스

`WorkerJobExecution`은 Core 도메인이다. `JobExecutionKey`는 위의 두 식별자를 묶는다. `JobExecutionRead`는 독립적으로 복원한 `WorkerJobExecution?`과 같은 조회에서 얻은 `ObservedAt`(DB 시각)을 담는다. EF 엔티티와 Redis 타입은 이 계약에 노출하지 않는다.

[IJobExecutionRepository](../../src/CloudSharp.Core/Abstractions/Persistence/Workers/IJobExecutionRepository.cs)의 모든 호출은 `CancellationToken`을 받는다. 표의 반환값은 `Task<Result<T>>`의 성공 값이며 변경을 등록하는 RP-59는 `Task<Result>`다.

| ID    | 메서드                              | 입력과 성공 결과                                                                                                                                                                                                                              |
| ----- | -------------------------------- | -------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| RP-58 | `ReadAsync` · `LockAndReadAsync` | 키로 한 건을 읽는다. 행이 없으면 `Execution = null`이다. 잠금 조회는 활성 트랜잭션에서 NotificationJob과 같은 `pg_advisory_xact_lock(hashtextextended('{group}/{eventId:N}', 0))`을 먼저 얻고 별도 SQL 문으로 읽는다. 아직 행이 없어도 알림 처리가 직렬화되고, 배포 중 NotificationJob과 새 경로도 서로 기다린다. |
| RP-59 | `StageOutcomeAsync`              | 잠금 아래 WK-01이 만든 알림의 `SUCCEEDED` 또는 `FAILED` 이력을 등록한다. 회차 1, 만료 시각 없음. 호출자가 `IUnitOfWork`로 저장한다. 다른 상태·회차나 이미 Id가 있는 이력은 `ArgumentException`으로 거절한다.                                                                                    |
| RP-60 | `TryAcquireAsync`                | WK-01이 선택한 `Start` 또는 `TakeOver` 한 가지만 시도한다. 성공하면 갱신된 `PROCESSING` 이력을 반환한다. 충돌·조건 불일치는 `null`이다. 자동으로 다른 실행에 인계하지 않는다.                                                                                                                |
| RP-61 | `TryRenewAsync`                  | WK-03이 넘긴 JobId·회차와 점유 기간으로 갱신한다. 1행이면 `true`, 0행이면 `false`다.                                                                                                                                                                          |
| RP-62 | `TryFinishAsync`                 | WK-01이 넘긴 JobId·회차에 대해 성공 또는 실패를 확정한다. 변경한 이력을 반환하며 0행이면 `null`이다.                                                                                                                                                                     |
| RP-63 | `TryConfirmDeadAsync`            | WK-04가 확인한 JobId·회차·FailureId가 모두 일치하는 `FAILED` 한 건만 `DEAD`로 바꾸고 DLQ ID를 저장한다. 0행이면 `false`다.                                                                                                                                          |

### 상태 전이와 쓰기 입력

- `WorkerJobExecution`은 신규 생성과 저장 상태 복원을 구분한다. [허용된 전이](../policies/worker-job-policies.md#실행과-중복)를 검사한 뒤 필요한 변경만 만든다. 저장소에는 Core가 선택한 전이와 비교할 원래 값을 전달한다. 저장소가 마지막 조회 결과를 기억하지 않는다.
- `JobClaim`에는 키, 수신 참조, 소비자 이름, 작업 종류와 계약 버전, 점유 기간을 담는다. `Start`는 새 JobId를, `TakeOver`는 기존 JobId·관찰한 회차·만료 시각을 담는다. 작업 종류는 이벤트 이름이고 `job_version`은 처리기의 `ContractVersion`이다. 처리기 없이 격리하는 v1 메시지에는 1을 쓴다. 인계는 최초 등록 버전을 유지하며 `TakeOver`에 담긴 계약 버전을 저장하지 않는다.
- 점유 기간은 마이크로초 단위여야 한다. PostgreSQL이 시각을 마이크로초까지만 저장하므로 그 미만 단위가 있으면 RP-60·61이 SQL을 실행하기 전에 `ArgumentException`으로 거절한다. 반올림하면 저장된 `lease_expires_at - heartbeat_at`이 요청한 기간과 달라져 WK-01의 점유 비교가 계속 실패한다.
- `JobLease`는 커밋된 JobId·회차와 해당 회차의 점유 기간이다. `JobCompletion`은 이 점유와 성공 요약 또는 확정 실패의 FailureId·코드를 담는다. `JobDeadConfirmation`은 JobId·회차·FailureId와 전송이 확인된 DLQ ID를 담는다. 수신 참조와 DLQ ID는 형식을 해석하지 않는 문자열이다.

### 점유와 조건부 갱신

- `t`는 각 SQL 문이 실행 중 `clock_timestamp()`로 한 번 측정한 PostgreSQL 시각이다. 트랜잭션 시작 시각(`now()`)을 쓰지 않으므로 만료 전에 연 트랜잭션이라도 만료 뒤에 실행한 갱신·확정은 0행이다. 한 문 안의 조건과 기록 값은 같은 `t`를 쓴다. RP-58의 `ObservedAt`도 조회 SQL에서 같은 방식으로 측정한다.
- RP-60 신규 등록은 `PROCESSING`, 회차 1, `started_at = heartbeat_at = t`, `lease_expires_at = t + leaseDuration`으로 삽입한다. `(source_event_id, consumer_group)` 충돌은 0행이다.
- RP-60 인계는 `PROCESSING`이고 관찰한 JobId·회차·만료 시각이 그대로이며 `lease_expires_at <= t`일 때만 한다. JobId와 `Delivery`의 키가 같은 행을 가리켜야 하며 다른 키의 JobId는 0행이다. 회차를 1 올리고 소비자 이름·Stream ID·heartbeat·만료 시각을 함께 바꾼다. `job_version`, `started_at`, 작업 종류는 바꾸지 않는다. 두 경로 모두 0행이면 WK-01이 RP-58로 최신 상태를 확인한다.
- RP-61·62는 **한 SQL 문**에서 `job_id`, `attempt`, `status = 'PROCESSING'`, `lease_expires_at > t`를 검사한다. 갱신은 `heartbeat_at = t`와 `lease_expires_at = t + leaseDuration`을 함께 기록한다. 확정은 `completed_at = t`로 설정하고 만료 시각을 비운다. 0행이면 Core가 점유 상실로 판단한다.
- 성공 시 필요한 경우 작은 `result_json`을 남긴다. 실패는 실패 당시의 `source_stream_id`, UUIDv7 `failure_id`, `last_error_code`와 `completed_at`을 보존한다. RP-63은 이 값을 유지한다. 0행일 때 WK-04는 RP-58로 같은 실패의 `DEAD`를 확인한 경우에만 ACK를 허용한다.
- RP-60~63은 호출한 유즈케이스가 연 트랜잭션에서 조건부 SQL을 즉시 실행한다. 커밋·롤백은 `ITransactionExecutor`가 맡는다. DB 오류는 0행과 구분하며 WK-01·04는 같은 오류로 반환한다. 커밋 결과가 불확실하면 ACK를 보류하고 재수신 때 이력을 확인한다. 이력 변경 자체로 Outbox 이벤트를 발행하지 않는다.

[EF 설정](../../src/CloudSharp.Infrastructure/Persistence/Configurations/WorkerJobExecutionConfiguration.cs)은 `lease_expires_at`과 `PROCESSING`에만 만료 시각을 허용하는 제약을 정의한다. RP-61이 바꾸는 `heartbeat_at`·`lease_expires_at`은 인덱스 키와 부분 인덱스 조건에 두지 않는다. 그래야 갱신이 HOT update가 되어 인덱스를 다시 쓰지 않는다. 만료 조회용 부분 인덱스가 있을 때는 갱신의 HOT 비율이 0%였고 인덱스가 2.3배로 커졌다([측정](../../benchmarks/sql/README.md#worker-job-포트)). 만료된 점유는 `(status, completed_at)` 인덱스로 `PROCESSING` 행만 읽어 찾는다.

## 업무 복구용 조회

| ID | Core 포트와 입력 | 결과 |
|---|---|---|
| RP-64 | `IJobDeliveryStatusReader.ReadLatestAsync(eventType, aggregatePublicId, ct)` | `Task<Result<JobDeliverySnapshot?>>`. 최신 이벤트와 그 EventId의 그룹별 실행 기록을 한 시점의 값으로 읽는다. Outbox 행이 없을 때만 성공 값 `null`이다. |
| RP-65 | [ITrashMaintenanceReader](../../src/CloudSharp.Core/Abstractions/Persistence/Trash/ITrashMaintenanceReader.cs)에 `ReadForUpdateAsync(operationPublicId, ct)` 추가 | 휴지통 작업 행을 잠그고 최신 `TrashOperationSnapshot`을 읽는다. |
| RP-66 | [IFileAnalysisMaintenanceReader](../../src/CloudSharp.Core/Abstractions/Persistence/FileAnalyses/IFileAnalysisMaintenanceReader.cs)에 `ReadAnalysisForUpdateAsync(analysisPublicId, ct)` 추가 | 분석 실행 행을 잠그고 최신 `FileAnalysis`를 읽는다. |
| RP-67 | 같은 포트에 `ReadUnplannedFileForUpdateAsync(filePublicId, ct)` 추가 | 파일의 `directory_entries` 행과 `files` 행을 [이 순서로](file-repositories.md#잠금과-트랜잭션) 잠근 뒤 계획 대상 여부와 `METADATA` 이력 부재를 다시 확인하고 파일 PublicId를 반환한다. |

RP-65~67은 현재 트랜잭션에서 `FOR NO KEY UPDATE`로 한 건만 잠근다. 대상이 사라졌거나 RP-67의 조건을 벗어나면 성공 값 `null`이다. 배치 조회는 후보 선정용이다. 잠금 대기 중 선행 복구가 커밋했을 수 있으므로 **잠금을 얻은 다음 별도 조회로** RP-64를 실행한다.

1. RP-64는 이벤트 종류와 대상 PublicId로 `outbox_events`를 찾는다. `occurred_at DESC, id DESC` 순서의 첫 행을 쓴다.
2. `JobDeliverySnapshot`에 EventId, 종류·버전·`analysisType`, 발행 상태·발행 시각·DB 조회 시각, 해당 EventId의 그룹별 실행 상태와 오류 코드를 담는다. 한 SQL 조회에서 최신 이벤트에 이력을 외부 조인한다. 실행 행이 없어도 발행 기록을 유지한다.
3. TR-06·TR-08·FA-03이 [JobDeliveryPolicy](../policies/worker-job-policies.md#업무-복구)에 조회 결과와 유예 시간을 넘긴다. 담당 그룹 선택, `Suspected` 경보 결정, 재요청 허용 여부는 Core가 정한다.

기존 `idx_outbox_recovery`와 `(source_event_id, consumer_group)` 유일 인덱스를 쓴다. EF 조회는 [공용 조회 확장](../../src/CloudSharp.Infrastructure/Persistence/DbContext/DbContextReadExtensions.cs)의 context와 token을 사용한다. 알려진 가용성 장애는 `DEPENDENCY_UNAVAILABLE`, 취소·SQL 오류는 예외로 전파한다. 조회 실패를 행 부재나 점유 경쟁으로 바꾸지 않는다.

## 검증 기준

- PostgreSQL의 두 연결에서 같은 키로 동시에 등록·인계해 성공한 회차가 하나인지, 만료와 동시에 이전 회차의 갱신·확정이 거절되는지 확인한다.
- 알림을 등록한 뒤 실패하면 롤백되고, 별도 실패 기록 전에 다른 전달이 성공했다면 그 이력을 덮어쓰지 않는다.
- 오래된 FailureId로 RP-63을 호출해도 현재 실패를 변경할 수 없다. 이력 저장 후 ACK가 유실되어도 알림과 업무 결과를 다시 만들지 않는다.
- 복구 두 건이 같은 대상을 읽어도 늦게 잠근 쪽은 새 Outbox 행을 보고 중복 요청을 건너뛴다. 분석 A의 격리가 같은 파일의 분석 B에 영향을 주지 않는다.
