# Outbox Relay 운영

[실행과 종료](../../../CloudSharp.Api/Workers/README.md) · [기존 DB용 SQL](../../../../ops/migrations/add_outbox.sql) · [장애별 복구 기준](../../../../docs/adr/outbox-worker.md#장애별-동작)

[PostgresOutboxRelay](PostgresOutboxRelay.cs)는 발행 가능한 행과 만료된 점유를 한 번에 최대 32건씩 선점한다. PostgreSQL 시각 기준 점유 기간은 30초다. 선점 결과를 모두 읽고 DB 트랜잭션이 끝난 뒤 `cloudsharp:events`의 `event` 필드로 발행한다. 빈 큐는 250ms 후 다시 조회한다.

- Redis 장애가 나면 다음 발행을 1초부터 최대 60초까지 지수적으로 늦추고 1초 미만의 무작위 지연을 더한다. 연결이 복구되면 다음 조회에서 발행 시각이 지난 건을 처리한다.
- DB 장애나 종료로 발행 결과가 저장되지 않으면 점유 만료 후 같은 EventId로 다시 발행한다. Redis Stream ID는 달라질 수 있다. 알림 Worker는 EventId와 소비자 그룹으로 중복 처리를 막는다.
- 계약을 복원할 수 없는 행은 `DEAD`로 격리하며 EventId와 `OUTBOX_INVALID_EVENT`를 오류 로그에 남긴다. 이 오류와 지연 증가는 운영 경보 대상으로 설정한다. 소비자 처리 실패는 해당 그룹의 DLQ에서 확인한다. 이미 발행한 행을 되돌리지 않는다.

## 점검 SQL

예약 시각이 미래인 건을 제외한 발행 대기 시간과 최초 저장 이후 경과 시간을 따로 확인한다. 재시도 대기 중에는 `available_at`이 바뀐다.

```sql
SELECT count(*) FILTER (WHERE status = 'PENDING') AS pending,
       count(*) FILTER (WHERE status = 'PENDING' AND available_at <= now()) AS ready,
       now() - min(available_at) FILTER (WHERE status = 'PENDING' AND available_at <= now()) AS ready_lag,
       now() - min(created_at) FILTER (WHERE status IN ('PENDING', 'PROCESSING')) AS oldest_unpublished_age,
       count(*) FILTER (WHERE status = 'PROCESSING' AND locked_until <= now()) AS expired_leases,
       count(*) FILTER (WHERE status = 'DEAD') AS dead
FROM outbox_events
WHERE status <> 'PUBLISHED';

SELECT event_id, event_type, attempts, created_at, last_error_code
FROM outbox_events
WHERE status = 'DEAD'
ORDER BY created_at, id
LIMIT 100;
```

대기가 계속 늘면 Relay 실행 여부와 PostgreSQL·Redis 연결부터 확인한다. 격리 행은 원인과 계약 버전을 확인하고 복구 대상을 별도로 판단한다. 점유가 남은 행을 수동 변경하면 중복 발행될 수 있다.
