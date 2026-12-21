# 소비자 그룹의 저장소·유즈케이스·정책 설계

> **설계안.** 현재 Worker는 Relay와 알림 소비자를 실행한다. 아래는 [단일 Worker 설계](consumer-group-execution.md#설계-결정)의 2단계에서 정할 계약과 3~6단계에서 연결할 작업이다.

**같은 메시지를 다시 받았을 때 업무를 다시 실행해도 되는가?** 실행 이력은 저장소가 읽고, 처리 여부는 정책이 정한다. 실행이 허용되면 Worker 유즈케이스가 알림·휴지통·파일 분석 업무를 호출한다.

| 설계 문서 | 여기서 정하는 것 |
|---|---|
| [Worker Job Repository · RP-58~67](../repositories/worker-job-repositories.md) | 어떤 키로 중복을 확인하고, 누가 점유를 갱신하거나 결과를 확정할 수 있는가? 복구할 때 무엇을 잠그고 조회하는가? |
| [Worker Job 유즈케이스 · WK-01·02](../use-cases/worker-job-use-cases.md) | 메시지를 어떤 명령으로 바꾸고, 어떤 업무를 어느 트랜잭션에서 호출하는가? 저장 후 중단되면 어디서 이어가는가? |
| [Worker Job 처리 정책](../policies/worker-job-policies.md) | 어느 그룹이 처리하는가? 성공·보류·실패 격리·재요청을 가르는 조건은 무엇인가? |

## 예시 — 휴지통 작업이 두 번 전달되면

1. `TrashOperationRequested`를 받은 `trash` 그룹이 RP-60으로 `(EventId, trash)`를 점유한다. WK-01이 작업 PublicId와 `{JobId:N}:{Attempt}`로 기존 TR-06을 호출한다.
2. TR-06이 작업을 완료하면 RP-62가 `SUCCEEDED`를 확정한다. 실행기가 그 뒤에 Redis에 처리 완료를 알린다(ACK).
3. 커밋 직후 ACK가 유실되면 같은 메시지가 다시 온다. RP-60에서 이미 `SUCCEEDED`임을 확인하므로 **TR-06을 다시 부르지 않고 ACK만 한다.**
4. 반대로 첫 회차의 점유가 아직 유효하다면 중복 메시지만 보류한다. 다른 휴지통 작업은 계속 처리한다. 첫 회차가 중단돼 점유가 만료되면 다음 회차가 같은 JobId로 인계받는다.

## 책임 경계

| 위치 | 역할 |
|---|---|
| Core / UseCases / Workers | WK-01 `ExecuteWorkerJobUseCase`가 처리 계약을 검증하고 담당 처리기를 호출한다. 처리기는 이벤트를 업무 명령으로 바꾸고 업무 결과를 돌려준다. |
| Core / UseCases / Notifications | WK-02 `ProjectNotificationsUseCase`가 수신자 조건을 계산하고 `INotificationStore`에 알림을 등록한다. |
| Core / Messaging·Policies | `EventCatalog`가 구독을 선언한다. 실패 분류, 전달 상태와 복구 가능 여부, 등록 검증은 외부 I/O 없는 정책으로 둔다. |
| Core / Abstractions / Messaging | 그룹별 처리기와 배치 소비 계약, TR-08·FA-03이 사용할 `IJobDeliveryStatusReader`를 둔다. |
| Infrastructure / Messaging | `ConsumerGroupRunner`가 Redis 수신·인계·ACK와 트랜잭션을 조율한다. `JobExecutionStore`가 이력을 저장하고 `DeadLetterWriter`가 실패한 메시지를 격리한다. |

[결정 6](consumer-group-execution.md#설계-결정)에 따라 실행 이력 쓰기는 Infrastructure 내부에 둔다. [Worker Job 초안](../../.llm/domains/worker-job.md#core-계약)의 `IJobExecutionRepository`가 나열한 동작은 RP-58~63에서 명세한다. 업무 복구에 필요한 Core 조회는 RP-64~67에서 명세한다.

## 구현 순서

| 단계 | 적용할 내용 | 확인할 결과 |
|---|---|---|
| 2 | WK-01·02의 입력·결과와 처리기 계약, 담당 배정·실패·등록 정책 | 가짜 처리기와 저장소로 명령 변환·오류 전파·중복 등록 거부 검증. 운영 중인 알림 소비 경로 유지 |
| 3 | 공통 실행기와 RP-58·59·63, WK-01 → WK-02 연결 | 알림과 성공 이력의 원자성, 격리 도중 중단 및 ACK 유실 복구 |
| 4 | 점유 만료 열과 RP-60~62 | 경합에서 한 회차만 인계, 만료된 회차의 확정 거부 |
| 5 | RP-64~67과 전달 상태 정책을 TR-08·FA-03에 연결 | 격리 우회 방지, `Suspected`에서 원본 보존과 경보만 수행 |
| 6 | TR-06·FA-01·02·04 처리기와 FA-02 분석 유형 대조 | 같은 파일의 검사·메타데이터 병렬 실행, 잘못된 유형의 단일 격리 |

[전체 구현 순서와 통합 검증](consumer-group-execution.md#11-구현-순서와-검증) · [이벤트와 DLQ 계약](../../contracts/events/README.md)
