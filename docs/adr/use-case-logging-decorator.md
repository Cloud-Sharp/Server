# 유즈케이스 로깅 데코레이터 설계

## 목적과 범위

유즈케이스가 실행될 때 이름, 소요 시간, 결과를 공통으로 기록한다. 각 유즈케이스는 업무 처리에 집중하고, 로깅은 호출을 감싸는 데코레이터가 담당한다. 첫 단계는 데코레이터 단독 검증까지이며 Auth 연결과 Space 스태시 복원은 후속 단계에서 진행한다.

## 실행 계약

- Core에 `IUseCase<in TInput, TOutput>`을 두고 `Task<Result<TOutput>> ExecuteAsync(TInput input, CancellationToken cancellationToken = default)`를 선언한다.
- API의 `Observability`에 `LoggingUseCaseDecorator<TInput, TOutput>`을 둔다. 데코레이터는 원래 입력과 취소 토큰으로 내부 유즈케이스를 한 번 호출한다.
- 반환된 `Result`는 같은 인스턴스로 전달한다. 취소와 예외는 그대로 전파한다. 로깅 공급자가 실패해도 호출자가 받는 결과와 예외는 보존한다.

## 로그 정책

호출이 종료되면 Debug 수준의 구조화 로그를 한 건 기록한다. 공통 필드는 유즈케이스 이름, 경과 시간, 실행 결과, 가능한 경우 `Activity`의 trace ID다. correlation ID는 기존 로그 scope를 사용한다.

| 실행 결과 | 기록할 추가 정보 |
|---|---|
| 성공 | 성공 상태 |
| `Result.Fail` | 실패 상태와 `ErrorCode` 메타데이터의 문자열 코드 |
| 취소 | 취소 상태 |
| 예외 | 예외 종료 상태와 예외 타입명 |

[Worker 실행 파이프라인](../use-cases/worker-job-use-cases.md#유즈케이스-목록)(WK-01)은 유즈케이스가 아니므로 데코레이터를 적용하지 않는다. 처리 결과와 실패 코드는 `ConsumerGroupRunner`가 기록하고, 파이프라인이 부르는 업무 유즈케이스에는 데코레이터가 그대로 적용된다.

로그는 정해진 필드만 사용한다. 입력·응답 본문, 토큰, 비밀번호, 오류 메시지는 기록 대상에서 제외한다. Debug가 비활성화되면 로그 필드 수집을 건너뛴다.

## 업무 이벤트와 Transactional Outbox

데코레이터의 완료 로그는 유즈케이스 호출 결과를 관측한다. 실제 변경이 일어난 도메인이 이벤트를 남긴다. 예를 들어 소유권 이전에는 Space 소유자 변경, 양쪽 Membership 변경과 `SpaceOwnershipTransferred`를 함께 저장한다. 현재 소유자를 다시 지정하면 성공 로그만 남고 이전 이벤트는 생기지 않는다.

1. Repository는 수락된 변경의 도메인 이벤트를 현재 시도에 수집한다. UnitOfWork가 공개 이벤트를 `PENDING` 행으로 바꿔 업무 변경과 함께 저장한다. `ITransactionExecutor`가 함께 커밋하거나 롤백한다. 상태 변화 없는 재전달만 공통 수집 포트로 등록한다.
2. Relay가 미발행 이벤트를 선점해 공용 Redis Stream에 발행한다. 인프라 장애와 선점 만료는 자동 복구하며 같은 `EventId`를 유지한다. `PUBLISHED`는 Redis의 발행 수락을 나타낸다.
3. 각 Consumer Group은 `(EventId, ConsumerGroup)`별 실행 이력으로 중복을 걸러낸다. 처리 실패가 확정되면 즉시 해당 그룹의 실패를 DLQ에 저장하고 격리 완료를 기록한 뒤 ACK한다. 수동 재시도는 후속 기능이다.

이벤트 payload는 이벤트 타입과 버전에 해당하는 스키마를 따른다. 외부 소비자에게는 PublicId를 사용하며 내부 숫자 ID와 민감정보는 외부 payload에서 제외한다. 유즈케이스 성공 로그는 호출 결과를 나타내고, Redis 발행 완료는 Outbox의 `PUBLISHED` 상태로 추적한다.

발행과 복구의 상세 기준은 [Outbox와 Worker 설계](outbox-worker.md)와 [이벤트 계약](../../contracts/events/README.md)을 따른다.

## 구현 후 검증 기준

단위 테스트로 내부 호출이 한 번만 일어나는지, 원래 취소 토큰이 전달되는지, 성공·실패 결과와 예외가 보존되는지 확인한다. 구조화 로그의 결과 분류, 민감정보 제외, Debug 비활성화, 로깅 공급자 실패도 검증한다.

Outbox 통합 테스트는 업무 변경과 이벤트의 커밋·롤백, 선점 만료, 발행 직후 중단과 중복 수신을 검증한다. 한 그룹의 실패가 다른 그룹의 성공에 미치는 영향과 DLQ 기록 중 장애의 복구는 [그룹별 검증 기준](outbox-worker.md#구현-순서와-검증-기준)을 따른다.
