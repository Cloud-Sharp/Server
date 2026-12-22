# Worker Job 유즈케이스

[ADR 결정 6](../adr/consumer-group-execution.md#설계-결정)에 따라 Core가 메시지 한 건의 처리 여부와 실행 이력 저장 순서를 결정한다. Infrastructure는 Redis 메시지를 읽고 Core의 결과에 따라 수신 확인(ACK) 또는 실패 메시지 전송을 수행한다. [저장소 계약](../repositories/worker-job-repositories.md) · [처리 정책](../policies/worker-job-policies.md)

## 유즈케이스 목록

**현재 구현 범위** — WK-01~04와 [업무별 처리기](#업무별-호출), PostgreSQL 실행 이력, Redis ACK·DLQ·유휴 시간 갱신을 연결했다. 점유 그룹(`trash`, `file-analysis`, `malware-scan`, `metadata`)은 저장소와 분석 어댑터가 [등록되면](../adr/consumer-group-execution.md#활성화-조건) 열린다. 지금은 외부 어댑터만 대역으로 바꾼 통합 테스트로 검증한다.

행위자는 시스템이다. HTTP 엔드포인트는 없다. WK-02~04는 Core의 [IUseCase](../../src/CloudSharp.Core/UseCases/IUseCase.cs)를 구현한다. 입력과 검증기는 기능별 폴더에, 결과는 해당 `Dtos`에 둔다. 아래 결과 타입은 `Task<Result<T>>`의 성공 값이다.

**WK-01은 유즈케이스가 아니다.** 메시지마다 다른 업무 유즈케이스를 감싸 실행 이력을 관리하는 [Worker 실행 파이프라인](../../src/CloudSharp.Core/Workers/)이며, 업무 처리기와 함께 `Core/Workers`에 둔다. 파이프라인은 유즈케이스를 부르지만 유즈케이스는 파이프라인이나 다른 유즈케이스를 참조하지 않는다. 이 방향은 [아키텍처 테스트](../../tests/CloudSharp.Architecture.Tests/DependencyRules/UseCaseDependencyRulesTests.cs)가 검사한다.

| ID    | 작업과 진입점                                                     | 사용 주체  | 명령                                                                       | 결과                                                             |
| ----- | ----------------------------------------------------------- | ------ | ------------------------------------------------------------------------ | -------------------------------------------------------------- |
| WK-01 | [담당 작업 실행](#담당-작업-실행-wk-01) · `IWorkerJobPipeline`          | Worker | `ReceivedJobMessage` — 수신한 항목 한 건                                        | `WorkerJobResult` — `Ack`, `Hold`, `WriteDeadLetter`           |
| WK-02 | [영속 알림 등록](#영속-알림-등록-wk-02) · `ProjectNotificationsUseCase` | Worker | `ProjectNotificationsCommand(StreamEvent Source)`                        | `ProjectNotificationsResultDto` — 등록할 알림이 없어도 성공               |
| WK-03 | [점유 갱신](#점유-갱신-wk-03) · `RenewJobLeaseUseCase`              | Worker | `RenewJobLeaseCommand(JobLease Lease)`                                   | `RenewJobLeaseResultDto` — `Renewed` 또는 `LeaseLost`            |
| WK-04 | [격리 완료](#격리-완료-wk-04) · `ConfirmJobDeadLetterUseCase`       | Worker | `ConfirmJobDeadLetterCommand` — 실행 키, JobId·회차·FailureId, 전송이 확인된 DLQ ID | `ConfirmJobDeadLetterResultDto` — `Ack` 또는 `Hold`              |

WK-01·03·04는 Core의 `IJobExecutionRepository`와 `ITransactionExecutor`를 사용한다. WK-01은 알림 저장 시 `IUnitOfWork`도 쓴다. 업무 호출은 [TR-06·FA-01·02·04](#업무별-호출), 주기 복구는 [TR-08·FA-03](#업무-복구-tr-08fa-03)이 맡는다.

## 수신부터 ACK까지

`ConsumerGroupRunner`는 원문을 보관한 채 항목마다 WK-01을 호출한다. 업무 실행 직전의 `JobContext`는 WK-01이 만든다. 수신 시점에는 JobId와 회차를 알 수 없다.

```csharp
public sealed record ReceivedJobMessage(
    string ConsumerGroup, string ConsumerName, string SourceMessageId,
    Guid? EventId, string? EventType, StreamEvent? Message);
```

이름·ID와 본문은 따로 해석한다. 해석할 수 없는 값은 `null`로 전달한다. `SourceMessageId`는 수신 참조이며 원문, Redis 연결·타입, EF 엔티티는 Core에 전달하지 않는다. 활성 그룹의 실행 방식과 점유 기간은 시작 시 검증한 설정으로 주입한다.

| WK-01 결과 | 실행기가 할 일 |
|---|---|
| `Ack(reason, notice?)` | 범위 밖, 성공 커밋 또는 기존 완료 이력을 확인했다. 현재 그룹의 **이번 수신 ID**만 ACK한다. 새 성공 경보가 있으면 기록한다. |
| `Hold(reason)` | 해당 항목을 미확인 상태로 둔다. 식별 불가·미등록은 경보한다. 가용성 장애는 해당 그룹이 대기 후 재시도한다. |
| `WriteDeadLetter(failure)` | 저장된 실패 정보와 해당 이벤트 원문을 [DLQ](../../contracts/events/README.md#dlq-메시지)에 쓴 뒤 WK-04를 호출한다. WK-04가 `Ack`를 반환할 때만 ACK한다. |

WK-01·04는 실행 이력 조회·쓰기·커밋이 실패하면 같은 오류로 `Result.Fail`을 반환하고 `Hold`나 처리기 실패로 바꾸지 않는다. 실행기는 `Result.Fail`, 취소, 커밋 결과 불명 또는 DLQ 전송 미확인 시에도 ACK를 보류한다. 오류가 `DEPENDENCY_UNAVAILABLE`이면 `Hold(DependencyUnavailable)`처럼 해당 그룹이 대기 후 재시도한다. 어댑터는 이력을 직접 읽거나 업무 처리기를 호출하지 않는다.

## 담당 작업 실행 (WK-01)

1. 명령 자체가 `null`이면 호출 오류다. 그룹·소비자 이름·수신 참조를 검증한 뒤 [담당 그룹](../policies/worker-job-policies.md#담당-그룹)을 결정한다. 식별 불가·미등록은 `Hold`, 범위 밖은 `Ack`로 끝낸다. 이 경로에서는 저장소를 부르지 않는다.
2. 담당 건에 대해 `(EventId, ConsumerGroup)` 키로 RP-58을 호출한다. [JobExecutionPolicy](../policies/worker-job-policies.md#실행과-중복)에 이력과 조회 시각을 넘긴다. `SUCCEEDED`·`DEAD`면 `Ack`, `FAILED`면 기존 FailureId로 `WriteDeadLetter`, 유효한 점유면 `Hold`다. 세 경로 모두 업무 호출이 없다.
3. 신규 또는 인계 가능한 건은 아래 실행 방식에 맞춰 실행권을 확보한다. 점유 방식은 RP-60에 넣을 계약 버전을 정하기 위해 점유 전에 처리기를 조회한다. 격리 담당으로 배정된 메시지는 조회를 생략한다.
4. 실행권을 확보한 뒤 격리 담당으로 배정된 메시지는 계약 검사를 생략하고 `JOB_SCHEMA_UNSUPPORTED`로 확정한다. 나머지는 처리기 등록 여부와 메시지 계약을 검사한다. 처리기 누락은 `JOB_HANDLER_NOT_FOUND`, 본문·버전·이름·EventId·payload 불일치는 `JOB_SCHEMA_UNSUPPORTED`다.
5. 계약을 통과한 경우에만 확보한 JobId·회차·그룹·소비자 이름·원본 EventId로 `JobContext`를 만들어 `IJobHandler.HandleAsync(context, message, ct)`를 호출한다. [실패 정책](../policies/worker-job-policies.md#실패와-연기)이 처리기의 `Result<JobOutcome>`과 예외를 분류한다. `Succeeded`·`Failed`·`Transient`·`Deferred`는 저장 전의 내부 판단이다.
6. `WorkerJobExecution`으로 허용된 상태 전이를 만들고, 성공 또는 확정 실패를 저장한다. **커밋을 확인한 뒤에만** `Ack` 또는 `WriteDeadLetter`를 반환한다. 이력 조회·저장 오류와 커밋 실패는 처리기 실패나 `Hold`로 바꾸지 않고 같은 오류로 반환한다.

### 알림 트랜잭션

- WK-01은 [트랜잭션 실행기](../../src/CloudSharp.Infrastructure/Persistence/Transactions/EfCoreTransactionExecutor.cs) 안에서 RP-58 `LockAndReadAsync`를 호출한다. 이력이 없으면 잠금을 유지한 채 처리기를 조회하고 계약을 검사한다. 계약을 통과하면 새 JobId와 회차 1로 알림 처리기를 통해 WK-02를 부른다.
- 성공하면 RP-59로 `SUCCEEDED`를 등록하고 `IUnitOfWork.SaveChangesAsync`로 알림과 함께 저장한다. `PROCESSING`은 기록하지 않는다. `StartedAt`·`CompletedAt`은 RP-58의 `ObservedAt`이 아닌 `IClock.UtcNow`에서 각각 얻는다. non-null `ResultJson`이 JSON 객체가 아니면 성공이 아닌 `JOB_PROCESSING_FAILED`다.
- 실패하면 트랜잭션 콜백에서 실패를 반환해 등록한 알림을 롤백한다. 일시 장애면 `Hold`로 끝낸다. **확정 실패만** 새 트랜잭션에서 같은 키를 다시 잠근다. 그 사이 저장된 이력이 있으면 2단계로 돌아가고, 없을 때만 RP-59로 `FAILED`를 등록·저장한다. 이때 처리기에 전달한 원래 JobId를 재사용하고 새 UUIDv7 FailureId를 발급한다.

### 점유 후 실행

- 짧은 트랜잭션에서 RP-58 `ReadAsync`로 이력을 읽고 정책이 신규 등록·인계를 허용하면 `(그룹, 이벤트 종류)`로 처리기를 한 번 조회한다. [RP-60](../repositories/worker-job-repositories.md#상태-전이와-쓰기-입력)의 `Start`와 `TakeOver`에는 처리기의 `ContractVersion`을 `JobVersion`으로 넣는다. 처리기가 없거나 격리 담당이라 조회를 생략한 경우에는 1을 쓴다. 저장소는 `Start`의 값만 `job_version`에 저장하고 인계 때는 최초 등록 버전을 유지한다.
- RP-60 `TryAcquireAsync`가 등록·인계 경쟁으로 `null`을 반환하면 다시 읽어 2단계를 적용한다. 다시 점유가 필요하면 이번 수신은 `Hold`로 끝내고 다음 전달에서 시도한다.
- **자신이 점유를 커밋한 뒤에만** 처리기 조회 결과를 재사용해 4단계를 적용한다. 처리기 누락·계약 위반 또는 격리 담당이면 heartbeat와 업무 호출을 생략하고 새 트랜잭션에서 RP-58·62로 실패를 확정한다.
- 계약을 통과하면 WK-01은 `IJobHeartbeat`로 갱신을 시작하고 점유 상실과 호스트 종료를 반영하는 취소 토큰을 처리기에 전달한다. TR-06·FA-01·02·04는 자체 트랜잭션을 연다. 업무 전체를 감싸는 트랜잭션은 없다.
- 처리 종료 시 새 갱신을 중지하고 진행 중인 WK-03이 끝날 때까지 기다린다. 점유 상실·일시 장애·`Deferred`이면 RP-62를 호출하지 않고 `Hold`로 끝낸다. heartbeat의 `RenewalFailed`는 정확히 `Hold(DependencyUnavailable)`이며 늦은 처리기 결과보다 우선한다. non-null 성공 `ResultJson`이 JSON 객체가 아니면 `JOB_PROCESSING_FAILED`로 확정한다.
- 그 외에는 새 트랜잭션에서 RP-58로 최신 이력과 DB 시각을 다시 읽는다. 별도 scope에서 WK-03이 연장한 만료 시각을 반영하되 **최초에 확보한 JobId·회차**로 성공·실패 전이를 검사한다. 다른 회차이거나 점유가 만료됐으면 결과를 버린다. RP-62도 같은 조건으로 갱신하고 0행이면 `Hold`를 반환한다. 업무 커밋 직후 중단됐다면 다음 회차가 같은 JobId로 업무 상태를 다시 확인한다.

## 영속 알림 등록 (WK-02)

`notification` 그룹의 [알림 10종](../events/consumer-groups.md#알림-수신자)을 담당한다. [NotificationJobHandler](../../src/CloudSharp.Core/Workers/Handlers/NotificationJobHandler.cs)가 WK-02를 호출한다.

1. `NotificationJobHandler`는 WK-01이 검증한 이벤트를 WK-02에 넘긴다. [NotificationProjection.Plan](../../src/CloudSharp.Core/UseCases/Notifications/NotificationProjection.cs)으로 알림 유형과 수신자 조건을 정한다. 요청자 없는 자동 영구 삭제처럼 계획이 없으면 저장소를 부르지 않고 성공한다.
2. 계획이 있으면 `INotificationStore.StageAsync(source, plan, clock.UtcNow, ct)`를 호출한다. [NotificationStore](../../src/CloudSharp.Infrastructure/Notifications/NotificationStore.cs)가 활성 사용자만 고르고 `(recipient_user_id, source_event_id, type)` 중복을 제외한다.
3. 성공하면 빈 결과 DTO를 반환한다. 실패하면 오류를 그대로 반환한다. WK-02는 트랜잭션을 열거나 직접 저장·ACK하지 않는다.

## 점유 갱신 (WK-03)

1. Infrastructure의 `JobHeartbeat`가 갱신 간격마다 새 scope에서 WK-03을 호출한다. 입력은 RP-60에서 확정한 JobId·회차·점유 기간이다. 업무와 같은 DbContext를 병렬 사용하지 않는다.
2. WK-03은 짧은 트랜잭션에서 RP-61을 호출한다. 1행 커밋이면 `Renewed`, 0행이면 `LeaseLost`다. 저장 오류와 취소는 점유 상실과 구분한다.
3. `Renewed`일 때만 어댑터가 해당 pending 메시지의 유휴 시간을 갱신한다. `LeaseLost` 또는 갱신 실패 시 반복을 멈추고 WK-01에 취소 신호와 사유를 전달한다. WK-01이 중지를 요청한 뒤에는 새 갱신을 시작하지 않는다.

## 격리 완료 (WK-04)

1. WK-01은 커밋된 실패의 실행 키·JobId·회차·FailureId·실패 시각·코드·최초 실패 수신 ID를 반환한다. `DeadLetterWriter`는 DB 트랜잭션 밖에서 원문과 함께 전송한다. 전송을 확인한 경우에만 실행기가 DLQ ID를 더해 WK-04를 호출한다.
2. WK-04는 RP-58로 읽은 JobId·회차·FailureId를 명령과 비교한다. 동일 실패가 이미 `DEAD`이면 `Ack`다. 같은 `FAILED`라면 `WorkerJobExecution`의 전이 검사를 거쳐 RP-63을 호출하고 커밋한 뒤 `Ack`를 반환한다.
3. RP-63이 0행이면 RP-58로 재조회한다. 같은 실패가 `DEAD`인 경우에만 `Ack`다. 이력이 없거나 다른 회차·실패라면 `Hold`와 경보로 끝낸다. 기존 DLQ ID를 덮어쓰지 않는다. RP-58·63의 오류와 커밋 실패는 0행이나 `Hold`로 바꾸지 않고 같은 오류로 반환한다.

전송과 `DEAD` 커밋 사이에 중단되면 같은 FailureId의 DLQ 항목이 여러 개 생길 수 있다. 재수신한 WK-01은 `FAILED`에서 격리만 이어가고 `DEAD`에서는 ACK만 지시한다.

## 업무별 호출

| 그룹과 이벤트 | 처리기 → 호출할 업무 | 재수신과 결과 처리 |
|---|---|---|
| `notification` · 알림 10종 | `NotificationJobHandler` → WK-02 | 등록할 알림이 없어도 성공 이력을 남긴다. |
| `trash` · `TrashOperationRequested` | `ProcessTrashOperationJobHandler` → [TR-06](trash-use-cases.md#작업-처리-tr-06) `ProcessTrashOperationCommand(aggregatePublicId, LeaseOwner)` | `LeaseOwner`는 `{JobId:N}:{Attempt}`다. 인계 후 이전 회차의 저장을 막는다. `PROCESSING`만 연기한다. |
| `file-analysis` · `FileCreated` | `PlanFileAnalysesJobHandler` → [FA-01](file-analysis-use-cases.md#분석-계획-fa-01) `PlanFileAnalysesCommand(aggregatePublicId)` | 파일이 없거나 계획할 유형이 없으면 성공이다. 이미 계획한 유형은 건너뛴다. 다른 계획이나 파일 변경과 저장이 겹치면 같은 호출에서 한 번 더 부른다. |
| `file-analysis` · `MalwareScanDisabled` | `CancelPendingMalwareScansJobHandler` → [FA-04](file-analysis-use-cases.md#스캔-중지-처리-fa-04) `CancelPendingMalwareScansCommand(occurredAt)` | 중단 후에도 최초 이벤트 시각을 유지해 이후에 시작한 검사를 취소하지 않는다. 끈 시각이 Worker 시각보다 5분 이내로 늦으면(제안) 시계 오차로 보고 연기한다. |
| `malware-scan`·`metadata` · `FileAnalysisPlanned` | `ExecuteFileAnalysisJobHandler` → [FA-02](file-analysis-use-cases.md#분석-실행-fa-02) `ExecuteFileAnalysisCommand(analysisPublicId, JobId, analysisType)` | 인계 후에도 같은 JobId를 쓴다. 점유 전에 저장된 분석 유형과 대조한다. 불일치 시 외부 실행 없이 `JOB_SCHEMA_UNSUPPORTED`를 반환한다. |

점유 처리기 네 개는 [LeasedJobHandler](../../src/CloudSharp.Core/Workers/Handlers/LeasedJobHandler.cs)에서 버전·실행 방식·계약 버전 선언을 함께 쓴다. FA-02 처리기는 하나이며 두 실행 그룹에 각각 등록한다. 실행 이력과 업무의 성공 여부가 다를 수 있다. 예를 들어 TR-06이 업무 실패를 저장해 정상 반환하면 Job은 성공이다. [업무 결과별 판정](../policies/worker-job-policies.md#업무-결과)

## 업무 복구 (TR-08·FA-03)

[TR-08](../../src/CloudSharp.Core/UseCases/Trash/Recoveries/RecoverTrashOperationsUseCase.cs)과 [FA-03](../../src/CloudSharp.Core/UseCases/FileAnalyses/Recoveries/RecoverFileAnalysesUseCase.cs)은 후보마다 트랜잭션을 열고 아래 잠금과 RP-64 조회를 순서대로 실행한다. RP-64는 최신 Outbox와 실행 이력을 반환한다. TR-08·FA-03이 [JobDeliveryPolicy](../policies/worker-job-policies.md#업무-복구)로 상태를 판정한다.

| 경로 | 먼저 잠글 대상 → RP-64 입력 | `None` 또는 `Succeeded`이고 업무 조건이 여전히 맞을 때 |
|---|---|---|
| [TR-08](trash-use-cases.md#작업-재시도복구-tr-08) | RP-65 작업 → `TrashOperationRequested`와 작업 PublicId | 재시도 가능 실패는 `Retry`, 전달 지연·도메인 점유 만료는 새 요청 이벤트를 등록한다. 재시도 소진 건은 제외한다. |
| [FA-03](file-analysis-use-cases.md#실행-복구-fa-03) 전달 누락·시간 초과 | RP-66 분석 → `FileAnalysisPlanned`와 **분석 PublicId** | 대기 중인 실행은 같은 분석 ID로 재전달한다. 시간 상한을 넘긴 실행은 실패 처리 후 업무 재시도 규칙을 적용한다. |
| FA-03 계획 누락 | RP-67 파일 → `FileCreated`와 **파일 PublicId** | FA-01과 같은 [계획 흐름](../../src/CloudSharp.Core/UseCases/FileAnalyses/FileAnalysisPlanningWorkflow.cs)으로 다시 계획한다. |

- `Unpublished`·`InFlight`·`Quarantined`·`Suspected`는 업무 변경과 이벤트 등록을 모두 건너뛴다. `Suspected`는 원본을 보존하고 경보에 필요한 EventId·그룹·경과 시간을 운영 로그에 전달한다. 조회 장애는 실패로 반환하고 남은 후보 처리를 중단한다.
- FA-03은 FA-01을 호출하지 않는다. 두 유즈케이스가 `FileAnalysisPlanningWorkflow`를 함께 쓰고 트랜잭션은 각자 연다. FA-01은 저장만 트랜잭션으로 묶고, FA-03은 RP-67 잠금을 보유한 트랜잭션에서 준비와 저장을 모두 실행한다.
- 실제로 저장된 건만 복구 건수에 포함한다. 업무 요청은 새 EventId를 발급한다. 인프라 인계는 기존 EventId와 JobId를 유지한다.

## 검증 기준

Core에서는 저장소·트랜잭션·처리기·heartbeat 대역으로 호출 순서와 결과를 확인한다. 실제 잠금·저장 경합은 [저장소 검증](../repositories/worker-job-repositories.md#검증-기준)에서, Redis 전송·ACK는 [Worker 통합 테스트](../adr/consumer-group-execution.md#그룹별-독립-처리와-복구)에서 확인한다.

- WK-01은 범위 밖에서 이력 조회 0회, 기존 완료·격리 대기·유효한 점유·점유 경쟁 패배·계약 위반에서 업무 호출 0회다. 신규·인계 성공 때만 확정된 회차로 업무를 호출한다. 이력 저장 오류는 같은 오류로 반환하고 `FAILED`로 확정하지 않는다.
- WK-02는 수신자 없음, 등록 성공, 등록 실패를 구분한다. 롤백과 실패 재등록 사이 다른 실행이 성공하면 해당 성공 이력을 보존한다.
- WK-03이 점유 상실을 통지한 직후 처리기가 성공을 반환해도 RP-62와 DLQ·ACK를 모두 생략한다. RP-62 자체가 0행인 경우도 같다.
- WK-04는 같은 실패의 중복 확인, 다른 FailureId, 조건부 쓰기 0행, 저장 오류·커밋 실패를 구분한다. 저장 오류와 커밋 실패는 같은 오류로 반환하고, 확인되지 않은 실패에는 ACK를 허용하지 않는다.
- 업무 실패를 저장한 TR-06과 처리가 중단된 TR-06을 구분한다. 전자는 ACK 후 업무 복구 대상이고, 후자는 ACK를 보류한다.
- TR-08·FA-03은 전달 상태 여섯 가지와 조회 실패를 각각 검증한다. 격리·유실 의심 건에는 새 이벤트, 시간 초과 전이, 재계획이 모두 없어야 한다.
