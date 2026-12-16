# 소비자 그룹

공용 Redis Stream의 이벤트를 누가 읽고 무엇을 하는지 정한다. 그룹의 중복 방지, 장애 복구, DLQ 격리는 [Outbox와 Worker 설계](../adr/outbox-worker.md#전달-흐름)와 [Worker Job 설계](../../.llm/domains/worker-job.md)를 따른다. 이벤트 이름과 payload는 [이벤트 계약](../../contracts/events/README.md#이벤트-목록)에, 도메인이 언제 무엇을 기록하는지는 [도메인 이벤트](README.md)에 있다.

2026-12-16에 정했다. [Messaging](../../src/CloudSharp.Infrastructure/Messaging)에는 README만 있고 Stream 소비 어댑터, 그룹 처리기와 실행 이력 저장소는 아직 없다.

## 구성

```text
공용 Redis Stream
├── file-analysis 그룹 (Worker)
├── trash 그룹 (Worker)
├── notification 그룹 (Worker)
└── Realtime 소비자 (API, XREAD, 그룹 아님) → SSE Connection Manager

DLQ Stream: 그룹별 실패를 보관한다. 자동으로 소비하지 않는다.
```

## 그룹

그룹 이름은 실행 이력의 `consumer_group`과 DLQ 메시지에 남는 고정된 논리 이름이다. 모든 그룹은 공용 Stream의 이벤트를 모두 읽고 담당하지 않는 종류는 바로 ACK한다.

| 그룹 | 담당 이벤트 | 실행하는 유즈케이스 |
|---|---|---|
| `file-analysis` | `FileCreated` | FA-01 분석 계획 |
| `file-analysis` | `FileAnalysisPlanned` | FA-02 분석 실행. 검사 판정 반영(FL-04)과 자동 태그(TG-08)를 포함한다. |
| `file-analysis` | `MalwareScanDisabled` | FA-04 스캔 중지 처리. `occurredAt`을 끈 시각으로 쓴다. 이벤트를 남길 시스템 설정 도메인은 아직 없다. [시스템 설정 이벤트](system-settings-events.md) |
| `trash` | `TrashOperationRequested` | TR-06 작업 처리. 대상 영구 삭제에 따른 공유 링크 폐기(SH-13)를 포함한다. |
| `notification` | `FileMalwareDetected` | 업로더, Space 소유자·관리자, 시스템 어드민에게 악성 탐지 알림을 저장한다. 알림 유형 이름과 payload는 알림 설계에서 정한다. [File 유즈케이스](../use-cases/file-use-cases.md) |
| `notification` | 그 밖의 원천 이벤트 | 알림 유형을 정할 때 채운다. 휴지통 작업 완료·실패를 요청자에게 알릴지도 이때 정한다. |

- `file-analysis`는 v1에서 하나로 둔다. 썸네일이 밀려 악성 검사가 늦어지면 검사(`MALWARE_SCAN`)와 미디어(`METADATA`·`THUMBNAIL`) 그룹으로 나눈다.
- 나머지 공개 이벤트는 아직 담당 그룹이 없다. 기록은 하지만 모든 그룹이 읽고 바로 ACK한다. 이벤트별 소비자는 [이벤트 계약](../../contracts/events/README.md#이벤트-목록)과 도메인별 이벤트 문서의 소비자 열에 있다. 소비자가 생기면 이 표와 두 곳을 함께 고친다.

## Realtime 소비자

SSE 연결을 가진 API 프로세스가 화면 갱신 신호를 보내려고 공용 Stream을 읽는다. 소비자 그룹이 아니므로 [그룹 처리 규칙](../adr/outbox-worker.md#전달-흐름)의 예외다. [SSE 전달 책임](../adr/outbox-worker.md#sse-전달-책임)

- `XREAD`로 시작 시점(`$`) 이후의 메시지만 읽는다. 실행 이력, ACK, pending, DLQ가 없다.
- 등록한 이벤트 종류만 연결된 사용자에게 재조회 신호로 보내고 받을 연결이 없으면 버린다.
- API가 재시작하면 SSE 연결이 모두 끊기고 클라이언트는 다시 연결한 뒤 화면을 다시 조회한다. 그래서 재시작하는 동안 놓친 신호는 복구하지 않는다.
- v1에서 처리하는 이벤트는 Mount 이벤트 다섯 개다. 그 Space의 소유자와 활성 멤버 중 연결된 사용자에게 `mounts.changed`를 보낸다. [Mount 변경 신호](mount-events.md#클라이언트-전달)

## 알림 전송

- `notification` 그룹이 Notification을 PostgreSQL에 저장한다.
- API의 SSE Connection Manager는 연결된 사용자의 알림을 짧은 주기로 각 연결의 cursor 이후부터 조회해 `notification.created`로 보낸다. 재연결할 때 `Last-Event-ID` 이후를 보충하는 조회와 같은 조회다. 주기의 기본값은 2초다.
- 지연을 줄여야 하면 PostgreSQL `LISTEN/NOTIFY`로 같은 조회를 바로 깨운다. Redis Pub/Sub 중계는 두지 않는다.

## 감사

감사는 소비자 그룹을 거치지 않는다. 유즈케이스가 업무 변경과 같은 트랜잭션에서 `audit_events`에 직접 저장하고 저장하지 못하면 변경을 롤백한다. 로그인 실패·권한 거부·요청 제한처럼 업무 트랜잭션이 없는 감사는 별도 트랜잭션으로 저장하고 실패하면 운영 경보를 보낸다. [관리자 우회 감사](../decisions/api-admin-bypass-audit.md) · [AuditEvent 설계](../../.llm/domains/audit-event.md)

## 그룹이 아닌 작업

아래 작업은 Stream을 읽지 않고 Worker 실행 모드에서 반복해서 돈다. 작업이 이벤트를 남기면 그 이벤트는 위 그룹이 처리한다.

| 작업 | 하는 일 |
|---|---|
| Outbox Relay | 발행할 수 있는 `PENDING` 행을 선점해 공용 Stream에 발행한다. |
| FA-03 실행 복구 | 전달이 끊긴 실행을 다시 전달하고 멈춘 실행을 시간 초과로 끝내며 계획이 빠진 파일을 다시 계획한다. |
| TR-07 보존 기간 만료 영구 삭제 | 보존 기간이 지난 루트의 PURGE 작업을 만든다. `TrashOperationRequested`를 거쳐 `trash` 그룹이 처리한다. |
| TR-08 작업 재시도·복구 | 실패한 작업을 다시 요청하고 lease가 끝났거나 전달이 빠진 작업을 다시 전달한다. |
| SH-12 공유 링크 만료 | 만료 시각이 지난 링크를 `EXPIRED`로 바꾼다. |
| TR-09, SH-14 정리 | 영구 삭제된 항목, 끝난 휴지통 작업과 끝난 공유 링크를 지운다. |
| Space 삭제 완료 | `DELETING` Space를 찾아 종속 리소스를 정리하고 사용량과 예약량이 0이면 `DELETED`로 바꾼다. 이벤트와 그룹을 두지 않는다. |
| 업로드 만료 정리 | 만료된 업로드와 예약 용량을 정리한다. |
| 보존 정리 | 만료된 알림, 보존 기간이 지난 Outbox 행과 실행 이력을 지운다. |
| Reconciliation | DB 상태와 저장소 객체가 어긋난 곳을 찾는다. |

TR-08과 FA-03은 다시 요청하기 전에 해당 그룹의 실행 이력과 DLQ를 확인해 격리된 작업을 우회하지 않는다. [업무 재시도와의 경계](../adr/outbox-worker.md#업무-재시도와의-경계)
