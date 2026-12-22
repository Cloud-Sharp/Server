-- worker-job-ports: 14일 보존 기간의 실행 이력. 이벤트 :events건을 5개 그룹이 나눠 받는다.
--   그룹 1 notifications              모든 이벤트(한 트랜잭션, PROCESSING 없음). 마지막 50건은 아직 처리 전이라 행이 없다.
--   그룹 2 trash                      e % 4 = 0
--   그룹 3~5 file-analysis-*          e % 2 = 1
-- 이벤트 e는 2026-12-01부터 3초 간격으로 시작했다(40만 건이면 약 13.9일).
-- 점유 그룹의 마지막 400개 이벤트는 PROCESSING이며, 그중 마지막 40개는 점유가 만료됐다.
-- 실패: trash는 e % 5000 = 12에서 FAILED(DLQ 기록 대기), metadata는 e % 7000 = 1에서 FAILED,
--       malware-scan은 e % 1000 = 7에서 DEAD, notifications는 e % 2000 = 3에서 DEAD.
-- 식별자: id = e * 8 + group. 이벤트·JobId·FailureId는 결정적인 UUIDv7 형식이다.

INSERT INTO worker_job_executions
    (id, job_id, source_event_id, consumer_group, source_stream_id, job_type, job_version, status,
     consumer_name, attempt, failure_id, dlq_message_id, result_json, last_error_code,
     started_at, heartbeat_at, lease_expires_at, completed_at)
OVERRIDING SYSTEM VALUE
SELECT src.id,
       ('00000000-0000-7000-9000-' || lpad(to_hex(src.id), 12, '0'))::uuid,
       ('00000000-0000-7000-8000-' || lpad(to_hex(src.e), 12, '0'))::uuid,
       src.consumer_group,
       (1764547200000 + src.e * 3000)::text || '-0',
       src.job_type,
       1,
       src.status::worker_execution_status_t,
       'worker-' || (src.e % 4),
       src.attempt,
       CASE WHEN src.status IN ('FAILED', 'DEAD')
            THEN ('00000000-0000-7000-a000-' || lpad(to_hex(src.id), 12, '0'))::uuid END,
       CASE WHEN src.status = 'DEAD' THEN (1764547200000 + src.e * 3000 + 5000)::text || '-0' END,
       CASE WHEN src.status = 'SUCCEEDED' AND src.g = 2 THEN '{"processedCount": 12}'::jsonb END,
       CASE WHEN src.status IN ('FAILED', 'DEAD') THEN 'JOB_PROCESSING_FAILED' END,
       src.started_at,
       CASE WHEN src.status = 'PROCESSING' THEN src.started_at ELSE src.started_at + interval '1 second' END,
       CASE WHEN src.status <> 'PROCESSING' THEN NULL
            WHEN src.e > :events - 40 THEN src.started_at + interval '5 minutes'
            ELSE timestamptz '2126-01-01 00:00:00+00' END,
       CASE WHEN src.status <> 'PROCESSING' THEN src.started_at + interval '2 seconds' END
FROM (
    SELECT e, g, e * 8 + g AS id,
           timestamptz '2026-12-01 00:00:00+00' + e * interval '3 seconds' AS started_at,
           CASE g WHEN 1 THEN 'notifications' WHEN 2 THEN 'trash' WHEN 3 THEN 'file-analysis-metadata'
                  WHEN 4 THEN 'file-analysis-thumbnail' ELSE 'file-analysis-malware-scan' END AS consumer_group,
           CASE g WHEN 1 THEN 'FileUploaded' WHEN 2 THEN 'TrashRequested' ELSE 'FileAnalysisPlanned' END AS job_type,
           CASE WHEN g > 1 AND e % 50 = 0 THEN 2 ELSE 1 END AS attempt,
           CASE WHEN g > 1 AND e > :events - 400 THEN 'PROCESSING'
                WHEN g = 1 AND e % 2000 = 3 THEN 'DEAD'
                WHEN g = 2 AND e % 5000 = 12 THEN 'FAILED'
                WHEN g = 3 AND e % 7000 = 1 THEN 'FAILED'
                WHEN g = 5 AND e % 1000 = 7 THEN 'DEAD'
                ELSE 'SUCCEEDED' END AS status
    FROM generate_series(1, :events) AS e
    CROSS JOIN generate_series(1, 5) AS g
    WHERE (g = 1 AND e <= :events - 50)
       OR (g = 2 AND e % 4 = 0)
       OR (g > 2 AND e % 2 = 1)
) AS src;

SELECT setval(pg_get_serial_sequence('worker_job_executions', 'id'), max(id)) FROM worker_job_executions;
