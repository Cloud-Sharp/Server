# 소비자 그룹의 저장소·유즈케이스·정책 설계

> **6단계까지 구현했다.** WK-01~04와 RP-58~67, 다섯 그룹의 처리기를 연결했고 [Worker 통합 테스트](../../tests/CloudSharp.Worker.IntegrationTests/)에서 점유·격리·복구와 같은 파일의 병렬 분석을 확인한다. 휴지통·분석 그룹은 [어댑터가 등록되면](consumer-group-execution.md#활성화-조건) 열린다.

**같은 메시지가 다시 왔을 때 업무를 반복해도 되는가?** [결정 6](consumer-group-execution.md#설계-결정)에 따라 Core의 WK-01이 메시지를 받은 시점부터 실행 이력을 조회하고 점유·업무 호출·결과 확정을 조율한다. Infrastructure는 PostgreSQL에서 쓰기 조건을 보장하고 Redis에 결과를 전달한다.

| 설계 문서 | 여기서 정하는 것 |
|---|---|
| [Worker Job Repository · RP-58~67](../repositories/worker-job-repositories.md) | 어떤 키로 중복을 확인하고, 누가 점유를 갱신하거나 결과를 확정할 수 있는가? 복구할 때 무엇을 잠그고 조회하는가? |
| [Worker Job 유즈케이스 · WK-01~04](../use-cases/worker-job-use-cases.md) | 메시지를 어떤 명령으로 바꾸고, 어떤 업무를 어느 트랜잭션에서 호출하는가? 저장 후 중단되면 어디서 이어가는가? |
| [Worker Job 처리 정책](../policies/worker-job-policies.md) | 어느 그룹이 처리하는가? 성공·보류·실패 격리·재요청을 가르는 조건은 무엇인가? |

## 예시 — 휴지통 작업이 두 번 전달되면

1. `ConsumerGroupRunner`가 `TrashOperationRequested`를 WK-01에 넘긴다. WK-01이 RP-58로 `(EventId, trash)`를 조회하고 이력이 없으면 RP-60으로 첫 회차를 점유한다.
2. 점유 커밋 뒤 WK-01이 작업 PublicId와 `{JobId:N}:{Attempt}`로 TR-06을 호출한다. 처리 중에는 WK-03이 점유를 갱신한다. 처리 후 WK-01은 RP-62로 `SUCCEEDED`를 커밋하고 `Ack`를 반환한다.
3. ACK가 유실되어 같은 이벤트가 다시 오면 WK-01은 RP-58에서 `SUCCEEDED`를 확인하고 **TR-06을 생략하고 ACK만 지시한다.**
4. 첫 회차의 점유가 유효하면 중복 메시지만 보류한다. 점유가 만료되면 RP-60 인계에 성공한 호출만 같은 JobId로 다음 회차를 실행한다. `FAILED`라면 기존 FailureId로 격리만 재개하고, DLQ 전송 확인 뒤 WK-04가 `DEAD`를 확정한다.

## 책임 경계

| 위치 | 역할 |
|---|---|
| Core / Domain/Workers | `WorkerJobExecution`이 점유 회차와 상태 전이를 검증한다. |
| Core / Abstractions/Persistence/Workers | `IJobExecutionRepository`(RP-58~63)와 `IJobDeliveryStatusReader`(RP-64)를 정의한다. |
| Core / Workers | WK-01 파이프라인이 처리 순서를 정하고 처리기로 업무 유즈케이스를 부른다. |
| Core / UseCases | WK-02는 알림을 등록하고, WK-03은 갱신, WK-04는 격리 완료를 담당한다. TR-08·FA-03이 잠금 조회(RP-65~67) 후 복구를 결정한다. |
| Core / Messaging·Workers·UseCases/Workers | `EventCatalog`가 담당 그룹을, 파이프라인 정책이 중복·실패·처리기 등록을, `JobDeliveryPolicy`가 업무 복구를 판정한다. |
| Infrastructure / Persistence/Repositories/Workers | `JobExecutionRepository`와 `JobDeliveryStatusReader`가 조회·잠금·조건부 쓰기와 DB 시각을 제공한다. |
| Infrastructure / Messaging | Redis 수신과 ACK, heartbeat의 주기 실행, 원문 DLQ 전송을 맡는다. |

## 구현 순서

| 단계 | 적용할 내용 | 확인할 결과 |
|---|---|---|
| 2 | `WorkerJobExecution`, Core 저장소 인터페이스, WK-01~04와 정책 | 상태 전이와 저장소 대역을 통한 실행 순서 검증. 기존 알림 소비 경로 유지 |
| 3 | RP-58·59·63, WK-01 → WK-02, DLQ 전송 → WK-04 연결 | 알림과 성공 이력의 원자성, 격리 도중 중단 및 ACK 유실 복구 |
| 4 | 만료 열과 RP-60~62, WK-03 연결 | 한 회차만 인계, 만료된 회차의 확정 거부 |
| 5 | RP-64~67과 전달 상태 정책을 TR-08·FA-03에 연결 | 격리 우회 방지, `Suspected`에서 원본 보존과 경보만 수행 |
| 6 | TR-06·FA-01·02·04 처리기와 FA-02 분석 유형 대조 | 같은 파일의 검사·메타데이터 병렬 실행, 잘못된 유형의 단일 격리 |

[전체 구현 순서와 통합 검증](consumer-group-execution.md#11-구현-순서와-검증) · [이벤트와 DLQ 계약](../../contracts/events/README.md)
