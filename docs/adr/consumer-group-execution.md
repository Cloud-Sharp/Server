# 단일 Worker 프로세스와 소비자 그룹 설계

> **1~6단계 구현 완료.** 다섯 그룹의 처리기, 기존 PostgreSQL 포트와 복구 주기를 연결했다. 악성 탐지 감사도 연결했으므로 분석 그룹은 운영 어댑터만 등록하면 열린다([활성화 조건](#활성화-조건)). 어댑터를 아직 만들지 않아 지금 `--worker`는 Relay와 `notification` 그룹만 실행한다.

**API 1개와 Worker 1개를 유지하고, 같은 파일의 바이러스 검사와 메타데이터 추출을 동시에 실행한다.** Worker 안에서 `file-analysis`가 분석을 계획하고 `malware-scan`과 `metadata`가 각각 자기 작업을 실행한다. 그룹마다 소비자를 하나씩 두고 실행 이력, 미확인 메시지, ACK와 실패 격리를 독립적으로 관리한다.

이 문서는 [Outbox와 Worker 설계](outbox-worker.md)의 [그룹별 실행 상태](outbox-worker.md#그룹별-실행-상태), [장애별 동작](outbox-worker.md#장애별-동작), [DLQ 기록](outbox-worker.md#dlq-기록과-수동-재시도)을 구현 단위로 구체화한다. [기존 실행 이력](../../.llm/database/integration-operations.md#worker_job_executions)에 점유 만료 시각을 추가한다. Outbox의 발행 상태 전이는 유지한다.

[운영 구성](#운영-구성) · [파일 한 건의 병렬 분석](#파일-한-건의-병렬-분석) · [분석 유형별 라우팅](#분석-유형별-라우팅) · [처리기 등록](#2-처리기-등록) · [실행 방식](#3-실행-방식과-실행-이력) · [실패 분류](#4-처리-결과와-실패-분류) · [DLQ](#5-dlq-기록-절차) · [Redis](#6-redis-소비-규칙) · [전달 상태 조회](#7-업무-복구의-전달-상태-조회) · [설정](#8-그룹별-설정) · [검증](#11-구현-순서와-검증)

## 설계 결정

| 번호 | 항목 | 결정 |
|---|---|---|
| 1 | [처리 실패 오류 코드](#처리-실패-오류-코드) | 처리기가 반환한 유효한 오류 코드를 우선한다. 분류할 수 없으면 `JOB_PROCESSING_FAILED`를 쓴다. |
| 2 | [카탈로그에 없는 이벤트](#카탈로그에-없는-이벤트) | 해당 메시지의 ACK를 보류하고 경보한다. 새 종류는 소비자 지원 후 발행하는 두 단계로 배포한다. |
| 3 | [TR-06 점유자](#도메인-점유와의-관계) | `WorkerId`는 `{JobId:N}:{attempt}`로 정하고 인스턴스 이름은 `consumer_name`에 기록한다. |
| 4 | [점유 만료](#점유-후-실행-leased) | `worker_job_executions.lease_expires_at`에 만료 시각을 저장하고 PostgreSQL 시각과 비교한다. |
| 5 | [전달 유실 의심](#7-업무-복구의-전달-상태-조회) | v1의 `Suspected`는 원본을 보존하고 경보만 보낸다. 자동 대조와 재발행은 하지 않는다. |
| 6 | [실행 이력의 책임](#1-구성-요소) | Core에 `WorkerJobExecution`과 `IJobExecutionRepository`를 둔다. Core의 Worker 실행 파이프라인(WK-01)이 중복 확인·점유·업무 실행·결과 확정을 조율하고, 유즈케이스가 알림 등록·점유 갱신·격리 완료(WK-02~04)를 맡는다. Infrastructure의 `JobExecutionRepository`가 PostgreSQL 잠금과 조건부 쓰기를 구현한다. Redis 수신·ACK·DLQ 전송은 메시징 어댑터가 맡는다. |

## 운영 구성

같은 `CloudSharp.Api` 빌드 결과물을 기본 모드와 `--worker` 모드로 각각 실행한다. [실행 명령과 전환 절차](../../src/CloudSharp.Api/Workers/README.md)

| 프로세스 | 시작 모드 | 현재 | 어댑터 등록 후 |
|---|---|---|---|
| API × 1 | 기본 실행 | HTTP, `RealtimeHub`, SSE | 동일 |
| Worker × 1 | `--worker` | Relay와 `notification` 소비자 | 같은 프로세스에 `trash`, `file-analysis`, `malware-scan`, `metadata` 소비자와 TR-08·FA-03 복구 주기 추가 |

```mermaid
flowchart LR
    subgraph API["API 프로세스 × 1"]
        Web["HTTP 요청 처리"]
        RT["RealtimeHub · 권한 확인 · SSE"]
    end
    subgraph Worker["Worker 프로세스 × 1"]
        Relay["Outbox Relay"]
        N["notification"]
        T["trash · 이동, 복원, 영구 삭제"]
        F["file-analysis · 계획과 스캔 중지"]
        V["malware-scan · 바이러스 검사"]
        M["metadata · 메타데이터와 썸네일"]
    end
    Web -->|업무 변경과 이벤트 커밋| DB[(PostgreSQL)]
    DB -->|Outbox 선점| Relay
    Relay -->|XADD| Stream["cloudsharp:events"]
    Stream -->|XREADGROUP| N
    Stream -->|XREADGROUP| T
    Stream -->|XREADGROUP| F
    F -->|분석별 실행과 Outbox 저장| DB
    Stream -->|XREADGROUP| V
    Stream -->|XREADGROUP| M
    Stream -->|XREAD| RT
    N -->|영속 알림 저장| DB
    DB -->|사용자별 알림 조회| RT
```

### 파일 한 건의 병렬 분석

스캔이 켜져 있고 검사 상태가 `PENDING`인 새 파일 `photo.jpg`를 예로 든다. 아래 EventId는 설명용이다. 각 행은 업무 변경과 같은 트랜잭션에서 Outbox에 기록되고 Relay를 거쳐 같은 Stream에 발행된다.

| EventId | 이벤트 | 담당 그룹 | 처리 결과 |
|---|---|---|---|
| E1 | `FileCreated` | `file-analysis` | FA-01이 파일 하나에 대해 검사와 메타데이터 실행을 각각 만들고 E2와 E3를 함께 커밋한다. |
| E2 | `FileAnalysisPlanned` · `MALWARE_SCAN` | `malware-scan` | FA-02가 원문을 검사하고 FL-04로 파일에 판정을 기록한다. |
| E3 | `FileAnalysisPlanned` · `METADATA` | `metadata` | FA-02가 파일 유형을 판별하고 자동 태그를 적용한다. 썸네일이 필요하면 E4를 만든다. |
| E4 | `FileAnalysisPlanned` · `THUMBNAIL` | `metadata` | 메타데이터 결과를 바탕으로 썸네일을 생성한다. |

E2와 E3는 같은 파일을 가리키지만 `analysisPublicId`, EventId, JobId가 각각 다르다. **두 그룹은 각자 메시지를 받는 즉시 실행할 수 있고 시작·완료 순서는 정해져 있지 않다.** E4만 E3의 결과에 의존한다. [스캔 정책](../decisions/virus-scan-policy.md)에 따라 검사를 생략하면 E2 없이 E3부터 진행한다.

API는 E1을 그룹 없이 `XREAD`로 읽고 권한이 있는 연결에 `contents.changed`를 보낸다. 분석을 기다리거나 개인 알림을 만들지 않는다. 이후 검사 판정과 분석 종료에 따라 [기존 SSE 계약](../events/consumer-groups.md#realtime-소비자)의 `file.scan.changed`와 `file.analysis.changed`로 화면을 갱신한다.

## 현재 코드 변경 범위

[Program.cs](../../src/CloudSharp.Api/Program.cs)는 [WorkerHost](../../src/CloudSharp.Api/Hosting/WorkerHost.cs)에서 실행 모드를 결정한다. Worker 옵션이 없으면 HTTP와 SSE를 시작한다. `--worker`는 HTTP 서버를 열지 않는다. 기존 `--outbox-relay`와 `--notification-worker`는 각 작업만 단독으로 실행한다. 서로 다른 모드를 섞어 지정하면 시작을 거부한다.

통합 호스트는 `IClock`, PostgreSQL, Redis를 한 번씩 등록하고 [AddOutboxRelay와 AddEventConsumers](../../src/CloudSharp.Infrastructure/Messaging/MessagingServiceCollectionExtensions.cs)를 함께 호출한다. [OutboxRelayWorker](../../src/CloudSharp.Api/Workers/OutboxRelayWorker.cs)와 [ConsumerGroupWorker](../../src/CloudSharp.Api/Workers/ConsumerGroupWorker.cs)는 각각 `BackgroundService`로 실행한다. 두 루프는 독립적으로 대기하고 재시도하며 호스트가 종료될 때 함께 중지 요청을 받는다.

통합 호스트의 [ConsumerGroupRunner](../../src/CloudSharp.Infrastructure/Messaging/RedisStreams/ConsumerGroupRunner.cs)가 항목마다 WK-01을 호출한다. `--notification-worker`는 기존 단독 소비 경로를 유지한다. 두 모드가 같은 그룹을 동시에 읽지 않도록 [전환 절차](../../src/CloudSharp.Api/Workers/README.md)를 따른다.

## 전환 전 소비자 구현과 한계

1단계의 소비자 그룹은 `notification` 하나였다. [NotificationGroupConsumer](../../src/CloudSharp.Infrastructure/Messaging/RedisStreams/NotificationGroupConsumer.cs)가 Redis 읽기·인계·ACK·DLQ 쓰기를 맡고, [NotificationJob](../../src/CloudSharp.Infrastructure/Notifications/NotificationJob.cs)이 실행 이력과 알림 저장을 맡는다.

| 전환 전 동작 | 다른 그룹에 적용할 때의 문제 |
|---|---|
| 그룹 이름(`Consumers.Notification`)과 처리 로직이 코드에 고정되어 있다. | 그룹을 더할 때마다 소비 루프와 실행 이력 코드를 복제해야 한다. |
| 한 트랜잭션 안에서 advisory lock, 기존 이력 확인, 알림 저장, `SUCCEEDED` 등록을 모두 끝낸다. `PROCESSING`은 저장하지 않고 `attempt`는 항상 1이다. | TR-06·FA-01·FA-02·FA-04는 자체 트랜잭션을 연다. [EfCoreTransactionExecutor](../../src/CloudSharp.Infrastructure/Persistence/Transactions/EfCoreTransactionExecutor.cs)는 중첩 트랜잭션을 거부하므로 업무 변경과 성공 기록을 한 트랜잭션에 넣을 수 없다. |
| `XAUTOCLAIM` 최소 유휴 시간이 30초다. | Redis 유휴 시간은 마지막 전달부터 센다. 몇 분 걸리는 TR-06·FA-02를 실행 중일 때 배포로 프로세스가 잠시 겹치면 새 소비자가 진행 중인 메시지를 인계받을 수 있다. |
| 한 항목에서 예외가 나면 같은 배치의 남은 항목을 처리하지 않는다. | 식별할 수 없는 항목이 인계될 때마다, 함께 인계된 항목도 다음 유휴 시간까지 밀린다. |
| 카탈로그에 없는 이벤트 종류는 담당 밖으로 보고 ACK한다. | 새 종류를 모르는 이전 버전 Worker가 먼저 받으면 그 그룹은 이벤트를 영영 처리하지 못한다. |
| [TR-08](../../src/CloudSharp.Core/UseCases/Trash/Recoveries/RecoverTrashOperationsUseCase.cs)과 [FA-03](../../src/CloudSharp.Core/UseCases/FileAnalyses/Recoveries/RecoverFileAnalysesUseCase.cs)은 전달 상태를 확인하지 않고 새 EventId로 다시 요청한다. | DLQ에 격리된 작업이 새 이벤트로 자동 재실행된다. [업무 재시도와의 경계](outbox-worker.md#업무-재시도와의-경계)와 출시 게이트를 어긴다. |

[Worker Job 도메인](../../.llm/domains/worker-job.md#core-계약)의 실행 이력과 [저장소·유즈케이스·정책](consumer-group-core-contracts.md)을 아래 구성으로 연결한다.

## 범위

- **포함** — Worker 호스트 통합, 분석 유형별 구독과 병렬 실행, 공통 실행기와 그룹별 처리기, 실행 이력, ACK와 DLQ, 업무 복구용 전달 상태 조회, 설정과 관측, 검증 기준
- **제외** — 그룹별 프로세스 배포와 자동 확장, DLQ 수동 재시도와 조회 API([후속 유즈케이스](../decisions/follow-up-use-cases.md#dlq-수동-재시도)), Redis 데이터 유실 대조([보존과 운영](outbox-worker.md#보존과-운영)), 실행 이력 보존 정리

## 분석 유형별 라우팅

[EventCatalog.AssignJob](../../src/CloudSharp.Core/Messaging/EventCatalog.cs)이 아래 규칙을 정의한다. 시작 검증, 메시지 소비, [FA-03 복구 조회](#7-업무-복구의-전달-상태-조회)에 같은 규칙을 쓴다. 이벤트 이름과 v1 payload, 공용 Stream, Outbox 스키마는 유지한다.

1. `FileCreated`와 `MalwareScanDisabled`는 기존대로 `file-analysis`가 맡는다. 이 그룹은 FA-01과 FA-04를 담당하므로 긴 검사나 썸네일 생성 중에도 다음 파일을 계획하거나 검사를 취소할 수 있다.
2. `FileAnalysisPlanned` v1은 `payload.analysisType`으로 담당 그룹을 하나만 선택한다. `MALWARE_SCAN`은 `malware-scan`, `METADATA`와 `THUMBNAIL`은 `metadata`에 배정한다. 최초 계획과 재시도 모두 같은 규칙을 따른다.
3. 각 그룹은 실행 이력을 만들기 **전에** 자기 담당인지 확인한다. 예를 들어 E2를 읽은 `metadata`는 자기 그룹의 ACK만 보낸다. E2의 실행 이력과 처리 결과는 `malware-scan`만 남긴다. `(source_event_id, consumer_group)` 유일 키는 서로 다른 그룹의 중복 실행을 막아 주지 않으므로 이 단계가 필요하다.
4. 이름과 EventId는 유효하지만 버전·유형을 해석할 수 없는 `FileAnalysisPlanned`는 `file-analysis`가 [계약 위반으로 격리](#4-처리-결과와-실패-분류)한다. 이 경우에도 FA-02는 호출하지 않는다. 그 외 이벤트의 고정 그룹과 화면 갱신용 `Screen` 판정은 유지한다.

## 그룹별 처리 흐름

**실행 순서 대기는 그룹의 동시 실행 수로 판단하고, ACK 보류는 이미 받은 메시지별로 판단한다.** 점유의 범위는 `(source_event_id, consumer_group)` 한 쌍이다. 같은 파일을 다루거나 같은 Worker 프로세스에서 실행한다는 이유로 다른 작업까지 보류하지 않는다.

```mermaid
flowchart TD
    C{"이 그룹에 실행 여유가 있나"}
    C -->|아니오| W["실행 순서 대기"]
    W -->|진행 중인 작업이 끝나면| R
    C -->|예| R["다음 항목 선택<br/>배치가 비면 XAUTOCLAIM 또는 XREADGROUP"]
    R --> UC["WK-01 담당 작업 실행"] --> D{"이름과 EventId를 읽을 수 있나"}
    D -->|아니오| H1["경보"]
    D -->|예| K{"카탈로그에 있는 종류인가"}
    K -->|아니오| H1
    H1 --> H2["이 메시지만 ACK 보류<br/>다음 항목으로 진행"]
    K -->|예| R1["담당 그룹 결정 · 분석 계획은 analysisType 확인"]
    R1 --> G{"이 그룹 담당인가"}
    G -->|아니오| A["ACK"]
    G -->|예| E["WK-01 실행 이력 조회와 점유"]
    E -->|SUCCEEDED, DEAD| A
    E -->|FAILED| Q["Infrastructure가 같은 FailureId로 DLQ 기록"]
    E -->|동일 작업의 점유가 유효함| L["처리기를 다시 호출하지 않음"]
    L --> H2
    E -->|새 실행, 만료 점유 인계| V{"버전과 계약이 유효한가"}
    V -->|아니오| F["FAILED 확정"]
    V -->|예| X["처리기 실행"]
    X -->|Succeeded| S["SUCCEEDED 확정"] --> A
    X -->|확정 실패| F --> Q
    Q --> DD{"WK-04가 DEAD를 확인했나"}
    DD -->|예| A
    DD -->|아니오| H2
    X -->|일시 장애, Deferred, 점유 상실| H2
```

### ACK 보류와 실행 순서 대기

| 구분 | 판단 시점과 조건 | 다음 동작 |
|---|---|---|
| 실행 순서 대기 | 다음 항목을 처리하기 전, 해당 그룹이 동시 실행 한도에 도달했다. | 실행 여유가 생기면 다음 항목을 확인한다. 순서를 기다린다는 이유로 실행 이력을 만들거나 ACK 여부를 결정하지 않는다. |
| 동일 작업의 점유로 인한 ACK 보류 | 수신한 메시지와 같은 EventId·그룹의 이력이 `PROCESSING`이고 점유가 만료되지 않았다. | 기존 실행과 회차를 유지한다. 중복 메시지만 미확인 상태로 남기고 같은 그룹의 다음 항목을 처리한다. 다시 전달되면 [실행 이력](#이미-실행-이력이-있을-때)을 재확인한다. |

예를 들어 `malware-scan`이 A 파일을 검사하는 동안 B 파일 검사는 **실행 순서를 기다린다**. 그동안 `metadata`는 A 파일의 메타데이터를 추출할 수 있다. 반면 Worker 재시작 직후 A의 검사 이벤트가 중복 발행되어 이전 회차의 점유가 유효한 상태에서 다시 수신되면 **A의 중복 메시지만 ACK를 보류한다**. B 검사는 A의 점유 만료까지 기다릴 필요가 없다.

두 표현 모두 DB에 저장하는 실행 상태가 아니다. `Deferred`는 호출된 처리기가 업무 사정으로 처리를 미룬다는 결과이며, 이때도 해당 메시지의 ACK를 보류한다.

## 1. 구성 요소

중복 수신 때 업무를 생략할지, 만료된 점유를 인계받을지, 이전 실패의 격리만 이어갈지는 실행 이력에 따라 달라진다. 이 판단과 트랜잭션 순서를 Core에서 함께 검증할 수 있도록 **메시지를 받은 시점부터 WK-01이 작업을 맡는다.** WK-01은 업무 유즈케이스를 감싸므로 유즈케이스가 아닌 실행 파이프라인으로 분류한다. 유즈케이스끼리 의존하지 않는다는 규칙을 예외 없이 지키기 위해서다.

| 위치 | 구성 요소 | 책임 |
|---|---|---|
| Core / Domain/Workers | `WorkerJobExecution` | 실행 식별자와 회차, 허용된 상태 전이, 성공·실패·격리 기록의 불변 조건을 지킨다. |
| Core / Abstractions/Persistence/Workers | [`IJobExecutionRepository`](../repositories/worker-job-repositories.md#실행-이력-저장소), `IJobDeliveryStatusReader` | 실행 이력 읽기·쓰기(RP-58~63)와 [업무 복구용 조회](#7-업무-복구의-전달-상태-조회)(RP-64)를 분리한다. |
| Core / Workers | [WK-01 담당 작업 실행](../use-cases/worker-job-use-cases.md#담당-작업-실행-wk-01) 파이프라인과 그룹별 처리기 | 담당과 중복을 판정하고 점유·업무 호출·결과 확정을 조율한다. 처리기는 이벤트를 업무 명령으로, 업무 결과를 `JobOutcome`으로 바꾼다. |
| Core / UseCases/Notifications | [WK-02 영속 알림 등록](../use-cases/worker-job-use-cases.md#영속-알림-등록-wk-02) | WK-01이 연 트랜잭션 안에서 수신자별 알림을 등록한다. |
| Core / UseCases/Workers | [WK-03 점유 갱신](../use-cases/worker-job-use-cases.md#점유-갱신-wk-03), [WK-04 격리 완료](../use-cases/worker-job-use-cases.md#격리-완료-wk-04) | heartbeat 때 현재 회차를 갱신하고, DLQ 전송 확인 뒤 해당 실패만 `DEAD`로 확정한다. |
| Core / Messaging·Workers·UseCases/Workers | `EventCatalog`와 [처리 정책](../policies/worker-job-policies.md) | 담당 그룹, 실행 이력별 다음 행동, 업무 결과, 복구 가능 여부와 등록 유효성을 판정한다. |
| Core / Abstractions/Messaging | `IJobHandler`, `JobContext`, `JobOutcome`, `JobMode`, `IJobHeartbeat`, `IConsumerGroupRunner` | 업무 호출, 점유 갱신의 시작·중지와 그룹별 배치 소비 계약을 정의한다. |
| Infrastructure / Persistence/Repositories/Workers | `JobExecutionRepository`, `JobDeliveryStatusReader` | EF 매핑과 SQL, 원자적 등록·잠금·조건부 갱신, DB 시각과 조회 결과를 제공한다. |
| Infrastructure / Messaging | `ConsumerGroupRunner`, `JobHeartbeat`, `DeadLetterWriter` | Redis 수신·인계와 ACK, 주기별 scope 생성, 유휴 시간 갱신, 원문을 포함한 DLQ 전송을 수행한다. |
| Api / Hosting | `WorkerHost` | `--worker` 모드에서 호스트 하나를 만들고 Relay와 활성 그룹별 서비스를 등록한다. 시작 전에 설정과 처리기를 검증한다. |
| Api / Workers | `OutboxRelayWorker`, 그룹별 `ConsumerGroupWorker` | Relay는 발행을, 각 소비자는 자기 그룹의 읽기와 재시도를 맡는다. |

### 한 호스트에서 실행하는 방법

- 공통 실행기로 전환할 때 `NotificationWorker`를 `notification`용 `ConsumerGroupWorker`로 교체한다. 같은 그룹을 읽는 기존 서비스와 새 서비스를 중복 등록하지 않는다.
- 활성 그룹마다 `IHostedService` 팩터리로 `ConsumerGroupWorker` 인스턴스를 하나씩 등록한다. 실행기 코드는 공통으로 쓰고 consumer 이름, 인계 커서, 재시도 대기 시간은 그룹별로 둔다. Relay와 그룹들을 한 루프에서 순서대로 기다리지 않는다.
- Redis 연결은 프로세스 안에서 공유한다. Relay는 배치마다, 소비자는 처리 항목마다 DI scope를 열어 `AppDbContext`와 트랜잭션을 분리한다. 오래 걸리는 파일 분석 중에도 Relay와 다른 그룹은 계속 처리할 수 있다.
- `malware-scan`과 `metadata`는 각각 실행 자리를 하나씩 갖는다. 두 실행기는 같은 파일의 원문을 각자 읽기 전용으로 열고 외부 처리는 DB 트랜잭션 밖에서 수행한다. 파일 단위 잠금이나 전체 그룹에 걸친 동시 실행 제한으로 두 작업을 직렬화하지 않는다.
- 일시 장애는 해당 루프에서 대기 후 재시도한다. 처리 실패는 해당 그룹의 [DLQ 절차](#5-dlq-기록-절차)를 따른다. 호스트 자체가 종료되면 발행과 모든 그룹의 소비가 함께 멈춘다. API는 계속 요청을 받을 수 있으나 새 이벤트는 Relay가 복귀할 때까지 Outbox에 쌓이고 그에 따른 SSE도 늦어진다.

호스트는 `IConsumerGroupRunner`로 배치를 요청한다. `ConsumerGroupRunner`는 항목마다 WK-01을 호출하고, 결과에 따라 현재 메시지를 ACK하거나 보류하거나 DLQ에 전송한다. DLQ 전송 후에는 WK-04의 확정 결과를 기다린다. 실행 이력 저장소와 처리기를 직접 호출하지 않는다.

WK-01·03·04는 `ITransactionExecutor`로 필요한 구간만 트랜잭션으로 묶는다. `IUnitOfWork`는 EF에 등록한 변경을 저장한다. PostgreSQL 시각과 현재 행을 대조하는 조건부 갱신은 저장소가 같은 트랜잭션 안에서 즉시 실행한다.

## 2. 처리기 등록

Core의 [IJobHandler와 처리 결과](../../src/CloudSharp.Core/Abstractions/Messaging/IJobHandler.cs)가 그룹·이벤트 종류·지원 버전·실행 방식·계약 버전을 선언한다. WK-01은 실행권을 확보한 뒤 `JobContext`와 검증한 메시지, 점유 상실 또는 종료 유예 만료 시 취소되는 토큰을 넘긴다. 아래 표는 각 그룹을 연결할 때의 등록 기준이다.

| 그룹 | 이벤트 (v1) | 호출 | 방식 | 다시 실행해도 안전한 근거 |
|---|---|---|---|---|
| `notification` | [알림 수신자](../events/consumer-groups.md#알림-수신자)의 10종 | WK-02가 `NotificationProjection.Plan` 후 `INotificationStore.StageAsync` 호출 | 한 트랜잭션 | 알림과 실행 이력을 같은 트랜잭션에 저장한다. `(recipient_user_id, source_event_id, type)`가 유일하다. |
| `file-analysis` | `FileCreated` | [FA-01](../use-cases/file-analysis-use-cases.md#분석-계획-fa-01) `PlanFileAnalysesCommand(aggregatePublicId)` | 점유 | 파일·유형별 실행이 이미 있으면 만들지 않는다. `ux_file_analyses_execution`이 중복을 막는다. |
| `file-analysis` | `MalwareScanDisabled` | [FA-04](../use-cases/file-analysis-use-cases.md#스캔-중지-처리-fa-04) `CancelPendingMalwareScansCommand(occurredAt)` | 점유 | 끈 시각 전에 계획된 대기·진행 중 검사만 취소한다. 취소된 검사의 늦은 결과는 버린다. |
| `malware-scan` | `FileAnalysisPlanned` · `MALWARE_SCAN` | [FA-02](../use-cases/file-analysis-use-cases.md#분석-실행-fa-02) 검사와 FL-04 판정 반영 | 점유 | 검사 실행의 상태와 JobId를 대조한다. |
| `metadata` | `FileAnalysisPlanned` · `METADATA`, `THUMBNAIL` | FA-02 메타데이터 추출·자동 태그 또는 썸네일 생성 | 점유 | 유형별 실행 상태와 JobId를 확인하고 최신 결과만 반영한다. |
| `trash` | `TrashOperationRequested` | [TR-06](../use-cases/trash-use-cases.md#작업-처리-tr-06) `ProcessTrashOperationCommand(aggregatePublicId, LeaseOwner)` | 점유 | 작업 상태, 도메인 lease, cursor로 이미 처리한 batch를 건너뛴다. |

- `(그룹, 이벤트 종류)`마다 처리기는 하나다. 두 실행 그룹은 각각 FA-02 처리기를 등록하고 `metadata`의 한 처리기가 두 유형을 맡는다. `file-analysis`에는 FA-02 처리기를 등록하지 않는다. 유형을 배정할 수 없는 경우 WK-01이 처리기 호출 없이 격리를 결정한다.
- 시작할 때 활성 그룹의 등록을 [EventCatalog](../../src/CloudSharp.Core/Messaging/EventCatalog.cs)와 대조한다. 처리기 누락·중복·담당 밖 등록, 지원하는 분석 유형의 누락·중복 배정을 거부한다. 실행 중 `JOB_HANDLER_NOT_FOUND`는 안전장치로 남긴다.
- FA-02는 [실행 명령](../../src/CloudSharp.Core/UseCases/FileAnalyses/Execution/ExecuteFileAnalysisCommand.cs)에 메시지의 분석 유형을 추가로 받아 점유 전에 저장된 실행의 유형과 대조한다. 잘못 배정된 메시지가 다른 유형의 실행기를 호출하는 일을 막는다.
- 처리기는 payload의 공개 ID만 쓴다. 내부 숫자 ID를 얻으려고 Outbox를 조회하지 않는다.
- 한 트랜잭션 처리기는 자체 트랜잭션을 열지 않고, WK-01의 트랜잭션에 변경을 등록한다. `Deferred`를 돌려줄 수 없다.
- 처리기가 [업무 실패를 저장한 경우](../policies/worker-job-policies.md#업무-결과) `Succeeded`에 경보 수준과 원인 코드를 담을 수 있다. WK-01은 `SUCCEEDED` 커밋 뒤에만 경보 내용을 반환한다.
- 점유 처리기는 자체 트랜잭션을 여는 유즈케이스를 부른다. 같은 JobId로 다시 불려도 도메인 상태를 보고 이미 끝낸 일을 건너뛰어야 한다.
- `ContractVersion`은 `job_version`에 저장한다. 처리 계약이 호환되지 않게 바뀌면 올린다.
- TR-06·FA-01·02·04는 필요한 포트를 모두 생성자로 받는다. 포트가 빠진 채 그룹을 열면 시작 검증에서 처리기를 만들지 못해 알림을 포함한 Worker 전체가 시작하지 않는다. 그래서 어댑터까지 등록된 그룹만 [연다](#활성화-조건).

## 3. 실행 방식과 실행 이력

### 한 트랜잭션 (Transactional)

WK-01이 알림 업무와 이력 저장의 트랜잭션 경계를 정한다.

1. `ITransactionExecutor` 안에서 RP-58 잠금 조회를 호출한다. PostgreSQL 구현은 `pg_advisory_xact_lock`으로 `{group}/{eventId:N}`을 잠근 다음 조회한다.
2. 이력이 있으면 [상태별 정책](#이미-실행-이력이-있을-때)을 적용한다. 없으면 WK-01이 JobId를 발급하고 WK-02를 호출한다.
3. 성공하면 알림과 RP-59의 `SUCCEEDED`를 한 번에 저장·커밋한다. `PROCESSING`은 저장하지 않는다.
4. 확정 실패면 롤백한 뒤 새 트랜잭션에서 같은 키로 RP-58을 다시 호출한다. 사이에 생긴 이력이 우선하고, 여전히 없을 때만 `FAILED`를 저장한다.
5. 일시 장애면 롤백하고 ACK를 보류한다. 커밋 결과가 불명확할 때도 재수신 후 이력을 확인한다.

### 점유 후 실행 (Leased)

실행 이력에 `lease_expires_at TIMESTAMPTZ NULL`을 둔다. `PROCESSING`일 때만 만료 시각이 있고, `SUCCEEDED`·`FAILED`·`DEAD`에서는 NULL이다. 한 트랜잭션 방식은 처리 중인 행을 만들지 않으므로 알림 이력은 늘 NULL이다. `heartbeat_at`은 마지막 점유 등록·갱신 시각으로 보존한다.

WK-01은 RP-58에서 읽은 상태와 DB 시각으로 신규 등록 또는 인계를 결정하고 RP-60의 조건부 쓰기가 커밋된 뒤에만 처리기를 호출한다. TR-06과 FA-01·02·04는 자체 트랜잭션을 사용한다. 처리 후에는 갱신 종료를 기다리고 RP-62로 결과를 확정한다.

아래 `t`는 각 조건부 쓰기에서 사용하는 PostgreSQL 시각이다. 등록·인계 시 해당 그룹의 점유 기간을 정하고 그 회차의 갱신에도 같은 기간을 쓴다. 설정을 바꿔도 진행 중인 회차의 만료 시각은 소급해서 바뀌지 않는다.

`CHECK ((status = 'PROCESSING') = (lease_expires_at IS NOT NULL))`로 상태와 만료 시각을 함께 묶는다. heartbeat가 바꾸는 `heartbeat_at`·`lease_expires_at`이 인덱스에 없어야 갱신이 HOT update가 되므로 `(status, heartbeat_at, id)`와 만료 조회 전용 인덱스는 만들지 않는다. 만료된 점유는 `(status, completed_at)` 인덱스로 `PROCESSING` 행만 읽어 찾는다. [측정](../../benchmarks/sql/README.md#worker-job-포트)

| 단계 | 조건과 갱신 | 결과 |
|---|---|---|
| 등록 | `PROCESSING`, `attempt = 1`, `heartbeat_at = t`, `lease_expires_at = t + 점유 기간`으로 삽입한다. | `(source_event_id, consumer_group)` 충돌 시 기존 이력을 읽는다. |
| 인계 | 같은 JobId의 `PROCESSING` 행에서 관찰한 회차와 만료 시각이 그대로이고 `lease_expires_at <= t`일 때만 회차를 1 올린다. 소비자 이름·메시지 ID와 두 시각을 함께 갱신한다. | 1행이면 새 점유자다. 0행이면 다시 읽어 판단한다. |
| heartbeat | 유효한 점유에서 `heartbeat_at = t`, `lease_expires_at = t + 점유 기간`을 함께 저장한다. | 갱신에 성공한 뒤에만 자기 pending 항목의 유휴 시간을 `XCLAIM … JUSTID`로 초기화한다. |
| 성공 | 유효한 점유에서 `SUCCEEDED`, `completed_at = t`, `result_json`을 저장하고 만료 시각을 비운다. | 커밋 후 ACK한다. |
| 실패 | 유효한 점유에서 `FAILED`, `failure_id`, `last_error_code`, `completed_at = t`를 저장하고 만료 시각을 비운다. | 커밋 후 [DLQ 절차](#5-dlq-기록-절차)로 넘어간다. |
| 처리기가 `Deferred` 반환 | 갱신하지 않고 heartbeat를 멈춘다. | ACK를 보류하고 점유가 만료된 뒤 다음 전달이 인계한다. |

- heartbeat와 성공·실패 확정은 한 SQL 문에서 `job_id = :id AND status = 'PROCESSING' AND attempt = :attempt AND lease_expires_at > t`를 검사한다. 만료된 회차는 새 점유자가 없어도 갱신할 수 없다. 갱신이 0행이면 `JOB_LEASE_LOST`로 처리하고 진행 중인 처리기를 취소한다. 해당 회차에서는 DLQ 기록과 ACK를 모두 중단한다.
- WK-01이 `IJobHeartbeat`로 갱신을 시작하면 Infrastructure가 주기마다 별도 DI scope에서 WK-03을 호출한다. WK-03의 RP-61 커밋이 확인된 뒤에만 Redis 유휴 시간을 갱신한다. 업무 트랜잭션의 `AppDbContext`를 공유하지 않는다.
- `attempt`는 점유 회차다. `TrashOperation.Attempt`·`FileAnalysis.Attempt` 같은 업무 재시도 수와는 별개다.
- 업무를 커밋한 뒤 `SUCCEEDED`를 기록하기 전에 중단되면, 다음 회차가 처리기를 다시 부른다. 이 틈은 [Worker Job 설계](../../.llm/domains/worker-job.md#장애-복구)가 허용한 범위이고, 앞 표의 재실행 근거로 막는다.
- `result_json`은 TR-06의 작업 상태처럼 작은 업무 결과를 담은 JSON 객체 또는 NULL이다. 처리 실패 코드는 `last_error_code`에 남긴다. 원본 payload, 개인정보, 예외 메시지는 결과에 넣지 않는다.

### 이미 실행 이력이 있을 때

| 상태 | 한 트랜잭션 | 점유 후 실행 | ACK |
|---|---|---|---|
| `SUCCEEDED` | 처리기를 건너뛴다(`JOB_DUPLICATE`). | 같다. | 즉시 |
| `DEAD` | 처리기를 건너뛴다. | 같다. | 즉시 |
| `FAILED` | 같은 FailureId로 DLQ 기록부터 이어간다. | 같다. | `DEAD` 확정 뒤 |
| `PROCESSING`, 점유 유효 | 해당 없음 | 동일 작업의 처리기를 다시 호출하지 않고 다음 항목으로 진행한다. | 이 메시지만 보류 |
| `PROCESSING`, 점유 만료 | 해당 없음 | 회차를 올려 인계한다. | 결과 확정 뒤 |

### 도메인 점유와의 관계

TR-06은 `TrashOperation`의 `WorkerId`·`LeaseExpiresAt`으로, FA-02는 `FileAnalysis`의 `JobId`로 업무 점유를 따로 확인한다. 실행 이력의 점유는 누가 실행 결과를 확정하고 ACK할지를 정한다. 업무 데이터를 지키는 것은 도메인 점유다.

- **휴지통.** TR-06의 `WorkerId`에는 `JobContext.LeaseOwner`를 넘긴다. 형식은 하이픈 없는 JobId와 실행 이력 회차를 합친 `{JobId:N}:{attempt}`(최대 43자)다. 동일 인스턴스가 인계해도 회차가 바뀐다. 인스턴스 이름은 `consumer_name`에만 기록한다. 새 회차가 도메인 점유를 얻은 뒤에는 [TrashOperationWriter](../../src/CloudSharp.Infrastructure/Persistence/Repositories/Trash/TrashOperationWriter.cs)가 이전 회차의 저장을 거절한다. 두 점유 기간은 같은 길이로 두되 만료 시각은 각각 관리한다. 이전 도메인 점유가 남아 있으면 TR-06은 `PROCESSING`을 반환하고 처리기는 `Deferred`로 끝낸다.
- **파일 분석.** FA-02에는 실행 이력의 JobId를 넘긴다. JobId는 회차가 바뀌어도 같으므로 인계 전후의 두 회차가 같은 실행을 처리할 수 있다. [FA 동시성](../use-cases/file-analysis-use-cases.md#동시성)대로 먼저 커밋한 결과만 남고 결과도 같으므로 회차를 따로 구분하지 않는다.
- **같은 파일의 서로 다른 분석.** 검사 판정과 메타데이터는 각각 자기 분석 행에 결과를 저장한다. 파일 판정과 자동 태그가 같은 파일 버전에서 충돌하면 [FA-02](../use-cases/file-analysis-use-cases.md#분석-실행-fa-02)가 최신 상태를 읽고 결과 반영 트랜잭션만 다시 시도한다. 먼저 끝난 메타데이터가 검사 상태나 [파일 접근 정책](../decisions/virus-scan-policy.md)을 바꾸지 않는다.

## 4. 처리 결과와 실패 분류

| 관측 | 분류 | 실행 이력 | ACK |
|---|---|---|---|
| 다른 그룹이 맡은 이벤트 또는 분석 유형 | 범위 밖 | 없음 | 해당 그룹에서 즉시 |
| `FileAnalysisPlanned`의 미지원 버전, 누락·미등록 `analysisType` | `file-analysis`만 `JOB_SCHEMA_UNSUPPORTED`로 격리 | `FAILED` → `DEAD` | 격리 그룹은 `DEAD` 뒤, 나머지는 범위 밖 |
| 지원하는 유형이지만 메시지와 저장된 분석 유형이 다름 | 메시지를 배정받은 그룹에서 `JOB_SCHEMA_UNSUPPORTED`로 격리 | `FAILED` → `DEAD` | `DEAD` 뒤 |
| 카탈로그에 없는 종류 | 해당 메시지 보류 | 없음 | 하지 않음. 최초 경보 후 다른 항목 계속 처리 |
| 이름이나 EventId를 읽을 수 없음 | 보류 | 없음 | 하지 않음. 경보. 같은 배치의 다른 항목은 계속 처리 |
| 지원하지 않는 버전, `EventCatalog.IsValid` 실패 | 확정 실패 `JOB_SCHEMA_UNSUPPORTED` | `FAILED` → `DEAD` | `DEAD` 뒤 |
| 처리기 없음 | 확정 실패 `JOB_HANDLER_NOT_FOUND` | `FAILED` → `DEAD` | `DEAD` 뒤 |
| `Succeeded` | 성공 | `SUCCEEDED` | 확정 뒤 |
| `Failed(code)`, 일시 장애가 아닌 `Result.Fail` | 확정 실패, 오류 코드는 아래 참고 | `FAILED` → `DEAD` | `DEAD` 뒤 |
| 처리되지 않은 예외 | 확정 실패 `JOB_PROCESSING_FAILED` | `FAILED` → `DEAD` | `DEAD` 뒤 |
| `DEPENDENCY_UNAVAILABLE`, DB·Redis 가용성 예외, 시간 초과, 종료에 따른 취소 | 일시 장애 | 그대로 | 하지 않음 |
| 처리기 밖으로 나온 PostgreSQL 교착(`40P01`)·직렬화 실패(`40001`) 예외 (제안) | 일시 장애. 롤백되어 남은 변경이 없으므로 같은 Job을 다시 처리한다. | 그대로 | 하지 않음 |
| 동일 작업의 유효한 점유 확인 | 처리기 호출 전 중복 수신 | 기존 회차 유지 | 이 메시지만 보류 |
| `Deferred` | 처리기 호출 후 업무 처리 연기 | 그대로 | 이 메시지만 보류 |
| heartbeat나 확정 시 점유 만료, 상태·회차 불일치 | 점유 상실 `JOB_LEASE_LOST` | 그대로 | 하지 않음 |

- 일시 장애와 점유 상실은 실패로 세지 않고 DLQ에도 보내지 않는다. [장애별 동작](outbox-worker.md#장애별-동작)대로 인프라 복구 횟수만으로는 격리하지 않는다.
- 예상할 수 있는 경합(다른 회차가 먼저 끝냄, 선행 작업 대기)은 처리기가 `Succeeded`나 `Deferred`로 바꿔 돌려준다. `JobFailurePolicy`가 일시 장애로 보는 `Result` 오류는 `DEPENDENCY_UNAVAILABLE` 하나뿐이다.

### 처리 실패 오류 코드

확정 실패로 분류한 뒤 `Failed(code)`의 코드 또는 `Result.Fail`의 첫 유효한 `ErrorCode`를 선택한다. 사전에 정의된 100자 이내의 코드만 허용한다. 유효한 코드가 없거나 예외를 분류할 수 없으면 `JOB_PROCESSING_FAILED`를 쓴다. WK-01이 판정한 계약 위반과 처리기 누락은 위 표의 전용 코드를 유지한다.

실행 이력의 `last_error_code`와 DLQ의 `errorCode`는 같은 값이다. DLQ 쓰기를 재개할 때도 저장한 코드를 그대로 쓴다. 처리기가 업무 실패를 정상 커밋하고 `Succeeded`를 반환하면 Job은 성공이며 `last_error_code`는 비워 둔다.

### 카탈로그에 없는 이벤트

이름과 EventId를 읽었지만 카탈로그에 없는 종류는 해당 그룹의 pending에 남긴다. 실행 이력과 DLQ 항목은 만들지 않는다. 최초 발견 시 경보하고 같은 그룹·종류의 반복 경보는 제한한다. 즉시 반복 조회하지 않고 [인계 최소 유휴 시간](#8-그룹별-설정)이 지난 뒤 다시 확인한다. 같은 배치의 다른 항목과 신규 메시지 처리를 계속한다.

1. 먼저 모든 소비자에 새 종류와 담당 그룹을 인식하는 버전을 배포한다. 필요한 처리기 등록을 검증한다.
2. 그다음 생산자에서 발행을 시작한다. 이미 보류한 항목은 새 카탈로그로 다시 판정한다. 담당 그룹은 처리하고 나머지 그룹은 ACK한다.

### 처리기별 결과 대응

| 처리기 | 유즈케이스 결과 | JobOutcome |
|---|---|---|
| TR-06 | 작업 `COMPLETED`, 또는 업무 실패를 저장한 `FAILED` | `Succeeded`. `TRASH_RETRY_EXHAUSTED`면 원래 원인을 Error 로그와 지표로 남긴다([TR-06 실패](../use-cases/trash-use-cases.md#작업-처리-tr-06)). |
| TR-06 | `PENDING` (앞선 작업 대기) | `Succeeded`. 선행 작업이 끝나면 새 요청 이벤트가 온다. |
| TR-06 | `PROCESSING` (다른 소유자의 도메인 lease가 유효하거나, lease를 잃고 중단) | `Deferred` |
| TR-06 | `RESOURCE_NOT_FOUND` | 확정 실패. 요청과 이벤트를 같은 트랜잭션에 저장하므로 작업이 없으면 정합성 문제다. |
| FA-01 | 파일이 없거나 계획 대상이 아님 (유즈케이스는 성공을 반환) | `Succeeded` |
| FA-01 | 다른 계획이나 파일 변경이 먼저 커밋됨 (`ANALYSIS_INVALID_STATE`, `PRECONDITION_FAILED`) | 같은 호출에서 FA-01을 한 번 더 부른다. 또 실패하면 확정 실패다. |
| FA-02 | 이미 끝난 실행, 또는 다른 JobId가 처리 중 (유즈케이스는 성공을 반환) | `Succeeded` |
| FA-04 | 성공 | `Succeeded` |
| FA-04 | 끈 시각이 Worker 시각보다 늦음 (`ANALYSIS_INVALID_STATE`) | 차이가 5분 이하(제안)면 시계 오차로 보고 `Deferred`, 넘으면 확정 실패 |
| 알림 | 수신자 없음 (`Plan`이 null) | `Succeeded` |

## 5. DLQ 기록 절차

Core가 격리 여부와 완료 조건을 정한다. Redis 전송은 두 DB 트랜잭션 사이에서 수행한다.

1. WK-01은 `FAILED`, `failure_id`(UUIDv7), `last_error_code`, `completed_at`과 실패 당시의 `source_stream_id`를 커밋한 뒤 `WriteDeadLetter`를 반환한다. 기존 `FAILED`면 같은 실패 기록을 반환한다.
2. `DeadLetterWriter`가 [DLQ 메시지 계약](../../contracts/events/README.md#dlq-메시지)대로 `cloudsharp:events:dlq`의 `failure` 필드에 쓴다. `event`에는 payload가 손상됐어도 받은 원문을 그대로 넣는다.
3. 전송이 확인되면 `ConsumerGroupRunner`가 WK-04를 호출한다. WK-04는 RP-58로 이력을 확인하고 같은 JobId·회차·FailureId의 `FAILED`에 한해 RP-63으로 DLQ ID와 `DEAD`를 저장한다.
4. WK-04가 커밋을 확인하거나 동일 실패의 기존 `DEAD`를 확인해 `Ack`를 반환할 때만 현재 수신 건을 ACK한다. 전송이나 확정 결과가 불분명하면 보류한다.

- 2와 3 사이에서 중단되면 같은 FailureId의 DLQ 메시지가 둘 생길 수 있다. 계약대로 FailureId가 같으면 한 건으로 본다.
- 경보 로그에는 그룹, EventId, JobId, FailureId, 오류 코드만 남긴다. payload와 예외 메시지는 남기지 않는다.
- DLQ Stream은 자동으로 읽지도, 잘라내지도 않는다. 정리 기준은 수동 재시도 설계에서 정한다.

## 6. Redis 소비 규칙

- 공용 Stream에 `notification`, `trash`, `file-analysis`, `malware-scan`, `metadata` 그룹을 둔다. 활성 그룹의 이름은 재시작해도 유지하고, consumer 이름은 시작할 때마다 `{group}-{인스턴스 ID}`로 새로 만든다. 그룹이 없을 때만 `0-0`에서 만들고 `NOGROUP`이면 다시 만든다.
- 새 배치를 가져올 때 `XAUTOCLAIM`으로 인계할 pending을 먼저 확인한다. 인계 배치를 한 번 처리한 뒤에는 `XREADGROUP >`로 신규 항목에도 처리 기회를 준다. 각 그룹은 한 번에 한 항목만 실행한다. 그룹 간에는 서로의 완료를 기다리지 않는다.
- 아직 읽지 않은 항목은 해당 그룹의 pending에 포함되지 않는다. 배치로 미리 받은 항목은 [실행 순서 대기](#ack-보류와-실행-순서-대기) 중에도 pending에 포함된다. 따라서 `XPENDING` 건수만으로 ACK 보류 건수를 판단할 수 없다.
- 점유 그룹은 `XAUTOCLAIM` 최소 유휴 시간을 lease보다 길게 둔다. DB에서 heartbeat 갱신에 성공한 뒤에만 `XCLAIM … JUSTID`로 자기 pending 항목의 유휴 시간을 초기화한다. Redis에서 인계받았어도 실행 권한은 [DB의 만료 시각과 회차](#점유-후-실행-leased)로 판단한다.
- 항목은 하나씩 독립적으로 실행한다. 한 항목의 예외가 다른 항목의 처리나 ACK를 막지 않는다.
- ACK는 범위 밖으로 판단했을 때, `SUCCEEDED`·`DEAD`를 확정한 뒤, 또는 이미 끝난 실행을 확인했을 때만 한다.
- pending 중에 Stream에서 지워진 항목(`XAUTOCLAIM`의 삭제 ID)은 그룹과 메시지 ID를 Error 로그에 남기고 경보한다. v1에서는 자동 대조나 재발행을 시작하지 않는다.

### 종료와 재시작

1. 종료 신호를 받으면 Relay의 신규 선점과 모든 그룹의 신규 읽기를 함께 중단한다. 공통 실행기는 진행 중인 작업을 그룹별 유예 시간 안에 마무리하고 남은 작업을 취소한다. 유예 시간은 동시에 계산하며 호스트 종료 제한은 가장 긴 유예보다 길게 둔다.
2. 결과를 확정하지 못한 메시지는 ACK하지 않는다. 재시작한 Relay는 발행 대기 행과 점유가 만료된 행을 같은 EventId로 발행한다. 이미 발행한 이벤트도 응답 유실로 다시 전달될 수 있다.
3. 재시작한 소비자는 같은 그룹의 pending을 인계받아 WK-01에 전달한다. WK-01은 `(source_event_id, consumer_group)`로 상태를 읽고, 유효한 점유가 있으면 해당 메시지만 보류한다. 완료된 업무는 반복하지 않는다.

## 7. 업무 복구의 전달 상태 조회

TR-08과 FA-03은 복구 대상 행을 잠근 뒤 `IJobDeliveryStatusReader`로 최신 발행·실행 기록을 읽는다. TR-06도 선행 작업이 끝날 때 RP-71로 대기 작업을 잠근 뒤 같은 검사를 거친다. Core의 [JobDeliveryPolicy](../policies/worker-job-policies.md#업무-복구)가 해당 기록과 유예 시간으로 `JobDeliveryState`를 정한다.

```csharp
// Core/Abstractions/Persistence/Workers

public interface IJobDeliveryStatusReader
{
    /// <summary>대상의 최신 Outbox와 해당 EventId의 그룹별 이력, 조회 시각을 읽는다. 행이 없으면 null이다.</summary>
    Task<Result<JobDeliverySnapshot?>> ReadLatestAsync(
        string eventType, Guid aggregatePublicId, CancellationToken cancellationToken = default);
}
```

| 상태 | 판정 | 복구가 할 일 |
|---|---|---|
| `None` | 그 대상·종류의 Outbox 행이 없다(보존 기간 경과 포함). | 업무 규칙대로 새로 요청할 수 있다. |
| `Unpublished` | 가장 최근 행이 `PENDING`·`PROCESSING`이다. | 건너뛴다. Relay가 발행한다. |
| `InFlight` | `PUBLISHED`이고 담당 그룹 실행이 `PROCESSING`이거나, 아직 실행 이력이 없지만 발행 후 유예 시간 이내다. | 건너뛴다. |
| `Succeeded` | 담당 그룹이 `SUCCEEDED`다. | 도메인 상태가 여전히 멈춰 있으면 새로 요청할 수 있다. |
| `Quarantined` | 실행이 `FAILED`·`DEAD`이거나 Outbox 행이 `DEAD`다. | 건너뛴다. 수동 재시도 대상이다. |
| `Suspected` | `PUBLISHED`이고 `published_at`부터 유예 시간이 지났지만 담당 그룹의 실행 이력이 없다. | 원본을 보존하고 [경보만 보낸다](#suspected-경보). |

- 조회는 기존 인덱스로 충분하다. Outbox의 `idx_outbox_recovery`(`event_type, aggregate_public_id, occurred_at`)와 실행 이력의 `(source_event_id, consumer_group)` 유일 인덱스를 쓴다.
- FA-03이 계획 누락을 확인할 때는 파일 PublicId로 `FileCreated`를 찾아 `file-analysis`의 이력을 확인한다. 전달 누락·시간 초과는 **분석 실행 PublicId**로 `FileAnalysisPlanned`를 찾고, 저장된 이벤트의 버전과 `payload.analysisType`에 [같은 라우팅 규칙](#분석-유형별-라우팅)을 적용한다. 따라서 `ReadLatestAsync`에 그룹 이름을 따로 넘길 필요가 없다.
- E2가 격리되고 E3가 성공하면 검사만 `Quarantined`이고 메타데이터는 `Succeeded`다. 다른 그룹의 범위 밖 ACK는 성공 이력이 아니다. 같은 EventId에 계약 오류로 격리된 이력이 있으면 담당 그룹 추론이 달라도 새 이벤트로 우회하지 않는다.
- 인프라 재전달은 기존 EventId와 담당 그룹의 JobId를 유지한다. 도메인 재시도는 새 실행과 새 `FileAnalysisPlanned`를 만들고 같은 유형의 그룹으로 보낸다. 후속 DLQ 수동 재시도는 기록된 실패 그룹만 대상으로 한다.
- 재전달 트랜잭션에서 작업·분석·파일 중 해당 행을 잠근 뒤 호출한다. 그래야 두 복구 Worker가 같은 대상을 동시에 요청하지 않는다.
- 예를 들어 TR-06이 업무 실패를 저장하고 끝난 작업은 `Succeeded`이므로 TR-08이 `Retry`할 수 있다. 처리 중 예외로 격리된 작업은 `Quarantined`이므로 건너뛴다.
- [TR-08](../use-cases/trash-use-cases.md#작업-재시도복구-tr-08)과 [FA-03](../use-cases/file-analysis-use-cases.md#실행-복구-fa-03)은 각각 `ITrashMaintenanceReader`와 `IFileAnalysisMaintenanceReader`로 잠근 대상이 여전히 복구 조건을 만족하는지 확인하고, `JobDeliveryGuard`가 허용할 때만 재시도하거나 다시 요청한다.

### Suspected 경보

**v1은 경보만 보낸다.** 실행 순서를 기다리는 메시지도 아직 실행 이력이 없을 수 있다. `Suspected`는 전달 상태를 조회할 때 계산하며, Outbox와 실행 이력에 새 상태를 저장하지 않는다.

- 경보에 EventId, 담당 그룹, 발행 후 경과 시간을 남긴다. 같은 EventId·그룹에 대한 반복 경보는 제한한다. 미해결 원본은 보존 기간이 지나도 정리하지 않는다.
- 원본은 `PUBLISHED`로 둔다. TR-08·FA-03은 이 건을 건너뛴다. Redis와 자동 대조하거나 같은 EventId로 재발행하지 않고, 새 EventId로 요청하거나 DLQ에 넣지도 않는다.
- 늦게 도착한 이벤트는 평소처럼 처리한다. 이후 조회에서는 생긴 실행 이력으로 다시 판정한다. Relay의 발행 응답 유실 시 재시도, pending 인계, ACK 유실 복구는 그대로 동작한다.

## 8. 그룹별 설정

### 활성화 조건

[WorkerHost](../../src/CloudSharp.Api/Hosting/WorkerHost.cs)는 그룹별 필수 포트가 DI에 모두 등록됐을 때 그 그룹과 복구 주기를 함께 연다. 포트는 `AddWorkerGroups`보다 먼저 등록한다. 별도 설정은 두지 않는다.

| 그룹 | 등록돼 있어야 하는 포트 | 함께 시작하는 복구 |
|---|---|---|
| `notification` | 없음. 항상 연다 | 없음 |
| `trash` | `ITrashFileStorageDeleter` | TR-08 |
| `file-analysis`, `malware-scan`, `metadata` | `IMalwareScanner`, `IMetadataExtractor`, `IThumbnailGenerator`, `IFileAnalysisPreviewKindSelector`, `IFileAnalysisAutoTagColorSelector`, [RP-107](../repositories/file-analysis-repositories.md#악성-탐지-감사-rp-107)을 구현한 `IFileAnalysisAuditWriter` | FA-03 |

- 분석 세 그룹은 함께 열거나 함께 닫는다. 검사기만 등록하고 `malware-scan`만 여는 구성은 없다.
- `WorkerHost.AnalysisPorts`는 처리 포트 다섯 개와 감사 포트를 함께 검사한다. 처리 포트가 모두 있어도 감사 포트가 빠지면 세 그룹과 FA-03을 시작하지 않으며, `trash` 같은 다른 그룹은 영향을 받지 않는다. 감사 포트는 PostgreSQL 저장소와 함께 등록된다.
- 열지 않은 그룹이 있으면 시작할 때 빠진 포트 이름을 Warning으로 남긴다. 그 그룹의 이벤트는 Stream에 남고, 그룹을 처음 열 때 `0-0`부터 읽는다.
- 스캔 사용 여부는 FA-01이 계획할 때 적용한다. 스캔을 꺼도 기존 메시지 처리를 위해 그룹을 유지한다.
- TR-08과 FA-03은 1분(제안)마다 실행한다. 첫 실행도 한 주기 뒤다. 시작하자마자 확인하면 중단된 동안 쌓인 메시지를 소비자가 읽기 전에 `Suspected`로 볼 수 있다.

현재 분석 소비자는 가동 전이므로 처음부터 분리된 그룹으로 시작한다. 가동한 뒤 구독을 바꾸면 과거 이벤트는 [발행 당시 담당 그룹](../../contracts/events/README.md)에 귀속하고 새 그룹에서 중복 실행하지 않는다.

공통 실행기는 활성 그룹의 `Workers:ConsumerGroups:{group}` 설정을 시작할 때 검증한다. 아래 시간은 기본값이며 P2-09·P3 시험 뒤 조정한다. [설정 키와 복구 기본값](../../src/CloudSharp.Api/Workers/README.md#설정)을 참고한다.

| 그룹 | 실행 방식 | 동시 실행 수 | lease | heartbeat 간격 | 인계 최소 유휴 시간 | 종료 유예 |
|---|---|---|---|---|---|---|
| `notification` | 한 트랜잭션 | 1 | 없음 | 없음 | 30초 | 10초 |
| `trash` | 점유 | 1 | 60초 | 20초 | 90초 | 30초 |
| `file-analysis` | 점유 | 1 | 60초 | 20초 | 90초 | 30초 |
| `malware-scan` | 점유 | 1 | 60초 | 20초 | 90초 | 30초 |
| `metadata` | 점유 | 1 | 60초 | 20초 | 90초 | 30초 |

실행 방식은 처리기 선언과 일치해야 한다. 점유 그룹의 lease는 heartbeat 간격의 3배 이상이고 `XAUTOCLAIM` 최소 유휴 시간보다 짧아야 한다. 각 그룹의 종료 유예는 호스트 종료 제한보다 짧게 둔다.

[Trash 유즈케이스](../use-cases/trash-use-cases.md#추가로-정할-항목)가 Worker 설계로 넘긴 설정 중 lease 길이는 이 표로 정한다. TR-06의 도메인 lease는 `trash` 그룹의 lease 값을 그대로 쓴다. batch 크기는 기본 100(제안)이며, batch 하나가 lease보다 충분히 짧게 끝나는지 P2-09 시험에서 확인해 확정한다. 최대 시도 수와 재시도 간격은 [Worker 설정](../../src/CloudSharp.Api/Workers/README.md#설정)에 있고, TR-07·TR-09의 주기는 이 문서의 범위가 아니다.

## 9. 관측

로그 필드는 EventId, EventType, ConsumerGroup, JobId, Attempt, Stream 메시지 ID, CorrelationId(헤더), 결과, ErrorCode, FailureId다. 결과는 성공, 확정 실패, 일시 장애, `Deferred`, 점유 상실, 중복, 범위 밖 중 하나다. 중복 수신 시 유효한 점유로 ACK를 보류한 경우와 완료 이력을 보고 ACK한 경우를 구분한다. 실행 순서 대기는 처리 결과로 집계하지 않는다.

| 지표 | 출처 |
|---|---|
| Worker 실행 여부, 재시작 횟수 | 프로세스 관리자 |
| 발행 대기 건수, 가장 오래된 발행 가능 행의 지연 | [Relay 점검 SQL](../../src/CloudSharp.Infrastructure/Messaging/OutboxRelay/README.md#점검-sql) |
| 그룹별 처리 결과 수, 처리 시간 | 실행기 |
| 분석 유형별 대기 시간과 실행 시간 | `FileAnalysisPlanned`의 담당 그룹과 `analysisType`별 집계. 다른 그룹의 범위 밖 ACK는 제외 |
| 그룹별 미확인 건수, 가장 오래된 유휴 시간 | `XPENDING` 요약 |
| 그룹 지연(아직 읽지 않은 항목) | `XINFO GROUPS` |
| 점유가 만료된 실행 수 | `PROCESSING` 중 `lease_expires_at`이 PostgreSQL 현재 시각 이하인 행, `(status, completed_at)` 인덱스 |
| 기준을 넘은 점유 회차 | 인계 시 `attempt` |
| DLQ 기록 대기 건수와 최장 대기 시간 | `FAILED` 행, `(consumer_group, completed_at, id)` 인덱스 |
| 미해결 격리 수 | `DEAD` 행 |
| 식별 불가 항목, 카탈로그 밖 항목 | 실행기 |
| 그룹별 `Suspected` 건수와 발행 후 최장 경과 시간 | TR-08·FA-03의 전달 상태 조회 결과 |

Worker 중단과 Relay 발행 정체는 전체 전달에 영향을 주므로 별도로 경보한다. 그룹별로는 최초 격리, DLQ 기록 대기 정체, 점유 만료 증가, 기준을 넘은 회차(반복된 `Deferred`나 인계), 식별 불가 항목을 감시한다. 지표 이름과 대시보드는 P1-09·P4-03에서 정한다.

## 10. 기존 동작과 달라지는 점

| 항목 | 전환 전 (1단계) | 공통 실행기 |
|---|---|---|
| 실행 구성 | API 1개와 `--worker` 1개. Worker에서 Relay와 알림 소비자를 함께 실행 | 같은 호스트에 그룹별 소비자 추가 |
| Redis 소비 | `notification`만 실행 | 준비된 그룹마다 소비자 1개. API는 계속 그룹 없이 `XREAD` 사용 |
| 파일 분석 | 카탈로그에 `file-analysis`만 지정, 소비자 미연결 | `file-analysis`가 계획과 스캔 중지를 처리하고 `malware-scan`과 `metadata`가 병렬 실행 |
| 호스트 중단 영향 | Relay와 알림이 함께 중단되고 재시작 후 각자 복구 | 추가 그룹도 같은 방식으로 복구 |
| 카탈로그에 없는 종류 | ACK | 보류와 경보, 2단계 배포 |
| 처리기 실패의 오류 코드 | `JOB_PROCESSING_FAILED` | 처리기 오류 코드 우선, 분류 불가 시 `JOB_PROCESSING_FAILED` |
| 배치 중 예외 | 남은 항목 중단 | 항목별로 격리 |
| 소비 포트와 이력 관리 | `INotificationConsumer`와 알림 전용 `NotificationJob` | `IConsumerGroupRunner`가 그룹별로 수신하고, Core의 WK-01·03·04가 `IJobExecutionRepository`를 통해 실행 이력을 관리 |
| 알림 실행 이력 | 한 트랜잭션 방식 | 변경 없음 |
| 실행 이력 스키마 | `heartbeat_at`만 있고 점유 그룹 미가동 | `lease_expires_at`과 상태 제약 추가, `(status, heartbeat_at, id)` 인덱스 제거 |
| TR-06 점유자 | 그룹 미연결 | `{JobId:N}:{attempt}` |
| 발행 후 실행 이력 부재 | 공통 전달 상태 조회 미연결 | 유예가 지나면 `Suspected`로 판단해 경보만 전송. 원본 보존 |

## 11. 구현 순서와 검증

| 단계     | 내용                                                                                                             | 검증                                                                                                                                                                                    |
| ------ | -------------------------------------------------------------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| 1 (완료) | `--worker`와 `WorkerHost`에 기존 Relay와 알림 서비스를 함께 등록했다.                                                           | [실행 모드 단위 테스트](../../tests/CloudSharp.Api.Tests/Hosting/WorkerHostTests.cs)와 [두 프로세스 통합 테스트](../../tests/CloudSharp.Api.IntegrationTests/Realtime/EventStreamEndpointTests.Worker.cs) |
| 2 (완료) | [저장소·유즈케이스·정책 설계](consumer-group-core-contracts.md)에 따라 `WorkerJobExecution`, Core 저장소 계약, WK-01~04와 정책을 작성한다. | Core 단위 테스트에서 저장소와 처리기 대역으로 중복·인계 경합·실패·격리 재개와 업무 호출 순서를 검증한다.                                                                                                                        |
| 3 (완료) | `JobExecutionRepository`의 알림·격리 경로(RP-58·59·63), 공통 소비자, DLQ 전송과 시작 검증을 연결한다.                                  | 알림과 성공 이력의 원자성, 실패 롤백 후 재검사, 격리 전후 장애, 기존 알림·SSE와 시작 검증을 확인한다.                                                                                                                        |
| 4 (완료) | 만료 열·제약·인덱스, RP-60~62, WK-03을 호출하는 타이머와 Redis 유휴 시간 갱신·종료 처리를 연결한다.                                            | 알림 이력에는 만료 시각이 없고, 테스트용 두 번째 그룹으로 점유 만료·인계 검증을 통과한다.                                                                                                                                     |
| 5 (완료) | `JobDeliveryStatusReader`와 RP-65~67, TR-08·FA-03의 전달 상태 판정과 경보를 연결한다.                                          | 담당 그룹별로 판정한다. 격리 건을 우회하지 않고 `Suspected`는 원본 보존과 경보만 확인한다.                                                                                                                             |
| 6 (완료) | `trash`와 분석 세 그룹의 처리기, RP-68~72와 TR-08·FA-03 주기를 연결하고 FA-02에 유형 대조를 적용한다. 그룹은 [활성화 조건](#활성화-조건)을 갖추면 열린다. | Worker 한 개에서 [같은 파일의 병렬 실행](#같은-파일의-병렬-실행-검증)과 휴지통 처리를 확인한다. [분석 통합 테스트](../../tests/CloudSharp.Worker.IntegrationTests/PostProcessing/ConsumerGroupTests.Analyses.cs) · [휴지통 통합 테스트](../../tests/CloudSharp.Worker.IntegrationTests/Cleanup/ConsumerGroupTests.Trash.cs) |

### 두 프로세스 검증

- 기본 모드와 `--worker`를 한 번씩 시작한다. API에만 HTTP와 SSE가 열리고 Worker에만 Relay와 알림 소비 루프가 하나씩 실행된다. 두 실행 옵션을 혼합하면 시작을 거부한다.
- 기존 [알림·SSE 통합 테스트](../../tests/CloudSharp.Api.IntegrationTests/Realtime/EventStreamEndpointTests.Outbox.cs)의 멤버 정지 시나리오를 두 프로세스로 검증한다. 테스트에서 Relay나 소비자를 직접 호출하지 않아도 API 요청 후 화면 갱신 신호와 영속 알림이 전달된다.
- 알림 소비가 지연되는 동안에도 Relay가 다음 이벤트를 발행한다. Worker를 중단한 동안 API에서 커밋한 이벤트가 재시작 후 발행되고, 이전에 커밋한 알림은 ACK 유실 후에도 중복 저장되지 않는다.

### 그룹별 독립 처리와 복구

4단계에서는 테스트용 구독 정보로 두 그룹에 같은 이벤트를 배정해 [ADR 6단계](outbox-worker.md#구현-순서와-검증-기준)를 검증한다. 실제 분석에서는 유형별로 서로 다른 이벤트를 처리하므로 아래 병렬 실행 검증을 별도로 수행한다.

[Worker 통합 테스트](../../tests/CloudSharp.Worker.IntegrationTests/)에서 PostgreSQL과 Redis로 다음을 확인한다.

- 같은 호스트의 두 그룹이 독립적으로 실행된다. 한 그룹에서 장시간 작업하거나 실패를 격리하는 동안 다른 그룹은 다음 메시지까지 처리하고 ACK한다.
- 동시 실행 한도가 1인 그룹에서 A 실행 중 B는 순서를 기다린다. B의 실행 이력은 아직 없고, A가 끝나면 B를 실행한다.
- 이전 회차의 점유가 유효한 A의 중복 메시지와 별도 작업 B를 차례로 받으면 A의 처리기 호출과 회차 증가 없이 B가 먼저 완료·ACK된다. A의 중복 메시지만 pending에 남는다.
- 종료 요청 직후 신규 선점과 읽기가 멈춘다. 유예 시간 안에 완료하지 못한 항목은 재시작한 단일 Worker가 인계한다.
- 같은 EventId가 두 번 발행돼도 그룹별 실행 이력은 하나이고, 처리기는 동시에 한 곳에서만 실행된다.
- 업무를 커밋한 뒤 `SUCCEEDED` 기록 전에 중단하면 다음 회차가 인계하고, 업무 결과는 한 번만 반영된다.
- 한 트랜잭션 방식의 알림 이력과 완료된 실행의 `lease_expires_at`은 NULL이다. 점유 중에는 heartbeat와 만료 시각이 함께 갱신되며 그룹 설정 변경이 기존 회차의 점유 기간을 바꾸지 않는다.
- PostgreSQL 시각이 만료 시각에 도달하면 이전 회차의 갱신과 성공·실패 확정은 거절되고 ACK하지 않는다. 동시에 인계를 시도해도 하나만 회차를 올린다.
- 같은 인스턴스가 인계해도 TR-06의 `WorkerId`가 달라진다. 새 회차가 도메인 점유를 얻은 뒤 이전 회차의 저장은 거절된다.
- 확정 실패 시 실행 이력과 DLQ에 같은 처리기 오류 코드가 남는다. 코드가 없거나 허용되지 않으면 `JOB_PROCESSING_FAILED`로 기록한다. 일시 장애는 격리하지 않는다.
- `FAILED` 커밋 뒤 DLQ 쓰기 전, 또는 DLQ 쓰기 뒤 `DEAD` 확정 전에 중단해도 같은 FailureId로 끝나고 처리기를 다시 부르지 않는다.
- 식별 불가 항목과 카탈로그 밖 항목만 ACK를 보류하고 같은 배치의 다른 항목과 신규 항목을 처리한다. 카탈로그 갱신 후 재수신하면 담당 그룹은 처리하고 나머지는 ACK한다.
- `Deferred`는 ACK하지 않고, lease가 만료된 뒤 인계되어 끝난다.
- 복구 유즈케이스는 `Unpublished`·`InFlight`·`Quarantined`·`Suspected`에서 새 이벤트를 만들지 않는다.
- 발행 후 실행 이력이 없으면 유예 시간 이내에는 `InFlight`, 이후에는 `Suspected`다. 후자는 경보만 발생하고 원본은 `PUBLISHED`로 보존된다. Redis 자동 대조·재발행과 업무 상태 변경이 없고, 이후 처리가 완료되면 `Succeeded`로 조회된다.

### 같은 파일의 병렬 실행 검증

PostgreSQL과 Redis를 사용하고 Worker 호스트는 하나만 띄운다. 검사기와 메타데이터 추출기에는 테스트가 시작을 관찰하고 완료를 허용할 수 있는 대역을 연결한다. 테스트는 `--worker`와 같은 등록 함수(`WorkerHost.AddWorkerGroups`)로 호스트를 만든다. 실제 `--worker` 프로세스로 돌리는 확인은 어댑터가 생긴 뒤에 한다.

1. `FileCreated`를 중복 전달해도 검사와 메타데이터 실행은 한 건씩만 생긴다. 두 작업의 분석 PublicId와 EventId가 다르고, 각 이벤트의 실행 이력은 담당 그룹에만 한 건 있어야 한다.
2. **두 실행기가 모두 시작될 때까지 어느 쪽도 완료시키지 않는다.** 제한 시간 안에 두 시작 신호를 받아야 한다. 검사부터 끝내는 경우와 추출부터 끝내는 경우 모두 먼저 끝낸 쪽이 독립적으로 커밋하고 ACK하는지 확인한다. 두 결과와 파일 판정·태그가 모두 남아야 한다.
3. 검사 작업을 DLQ에 격리해도 메타데이터와 필요한 썸네일은 완료된다. 반대 방향도 검증한다. Worker 재시작과 중복 발행 후에도 성공한 작업은 반복되지 않으며 FA-03은 격리를 우회하지 않는다.
4. 스캔이 꺼져 있으면 메타데이터만 계획된다. 검사 도중 스캔을 끄면 FA-04가 해당 검사를 취소하고 늦은 검사 결과는 버린다. 메타데이터 작업은 계속된다.
5. 분석 유형 누락·미지원, 저장된 유형과의 불일치는 실행기 호출 없이 한 그룹만 격리한다. 잘못된 유형 매핑이나 처리기 중복 등록은 시작 검증에서 거부한다.
6. 탐지 감사 포트를 뺀 구성에서 분석 세 그룹과 FA-03이 모두 비활성인지 확인한다. 전체 구성을 갖추면 악성 판정이 파일에 반영될 때만 시스템 감사 한 건이 함께 커밋된다.

## 구현 단계에서 맞출 문서

- [실행 이력 스키마](../../.llm/database/integration-operations.md#worker_job_executions)의 만료 시각·상태 제약·인덱스
- [소비자 그룹](../events/consumer-groups.md)과 [파일 분석 이벤트](../events/file-analysis-events.md)의 검사·메타데이터 구독 배정
- [이벤트 계약](../../contracts/events/README.md)의 `FileAnalysisPlanned` 소비자, DLQ 예시의 실패 그룹, 카탈로그 밖 종류의 처리와 오류 코드
- [Trash 유즈케이스](../use-cases/trash-use-cases.md)와 [FileAnalysis 유즈케이스](../use-cases/file-analysis-use-cases.md)의 복구 주기와 유예 시간 등 Worker 설정
- [Worker 실행](../../src/CloudSharp.Api/Workers/README.md)의 전환 절차와 [Redis 소비 규칙](../../src/CloudSharp.Infrastructure/Messaging/RedisStreams/README.md), [Compose](../../deploy/compose/README.md)와 [systemd](../../deploy/systemd/README.md)의 실행 명령
