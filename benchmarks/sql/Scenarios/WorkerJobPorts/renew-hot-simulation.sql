-- 실행: dotnet run --project benchmarks/sql -- sql worker-job-ports -f benchmarks/sql/Scenarios/WorkerJobPorts/renew-hot-simulation.sql
\set ON_ERROR_STOP on
\pset pager off
-- RP-61 갱신의 HOT update 비율을 정상 상태에 가깝게 잰다. 시나리오 테이블은 건드리지 않고 같은 정의의 임시 테이블을 쓴다.
-- 매 라운드: 새 PROCESSING 20행 삽입(커밋) → 점유 중인 모든 행을 한 행씩 갱신(행마다 커밋, RP-61과 같은 SET·WHERE)
--            → 점유 중인 행이 200을 넘으면 가장 오래된 20행을 SUCCEEDED로 확정. 정상 상태에서 행마다 약 10번 갱신된다.

DROP TABLE IF EXISTS sim_jobs;
DROP TABLE IF EXISTS sim_results;
CREATE TABLE sim_results (config text, renews bigint, hot bigint, heap_kb bigint, index_kb bigint, ms bigint);

CREATE OR REPLACE PROCEDURE sim_run(config text, rounds int, batch int, inflight int)
LANGUAGE plpgsql AS $$
DECLARE
    r int;
    j record;
    renews bigint := 0;
    hot bigint := 0;
    started timestamptz := clock_timestamp();
BEGIN
    FOR r IN 1..rounds LOOP
        INSERT INTO sim_jobs (job_id, source_event_id, consumer_group, source_stream_id, job_type, status,
                              consumer_name, attempt, started_at, heartbeat_at, lease_expires_at)
        SELECT gen_random_uuid(), gen_random_uuid(), 'file-analysis-metadata', '1-0', 'FileAnalysisPlanned',
               'PROCESSING', 'worker-1', 1, clock_timestamp(), clock_timestamp(), clock_timestamp() + interval '5 minutes'
        FROM generate_series(1, batch);
        COMMIT;

        FOR j IN SELECT job_id, attempt FROM sim_jobs WHERE status = 'PROCESSING' LOOP
            -- CALL 안에서는 COMMIT해도 xact 카운터가 누적되므로 문장 전후 차이로 센다.
            renews := renews - pg_stat_get_xact_tuples_updated('sim_jobs'::regclass);
            hot := hot - pg_stat_get_xact_tuples_hot_updated('sim_jobs'::regclass);
            UPDATE sim_jobs AS execution
               SET heartbeat_at = clock_timestamp(),
                   lease_expires_at = clock_timestamp() + interval '5 minutes'
             WHERE execution.job_id = j.job_id
               AND execution.attempt = j.attempt
               AND execution.status = 'PROCESSING'
               AND execution.lease_expires_at > clock_timestamp();
            renews := renews + pg_stat_get_xact_tuples_updated('sim_jobs'::regclass);
            hot := hot + pg_stat_get_xact_tuples_hot_updated('sim_jobs'::regclass);
            COMMIT;
        END LOOP;

        IF (SELECT count(*) FROM sim_jobs WHERE status = 'PROCESSING') > inflight THEN
            UPDATE sim_jobs
               SET status = 'SUCCEEDED', completed_at = clock_timestamp(), lease_expires_at = NULL
             WHERE id IN (SELECT id FROM sim_jobs WHERE status = 'PROCESSING' ORDER BY id LIMIT batch);
        END IF;
        COMMIT;
    END LOOP;

    INSERT INTO sim_results
    SELECT config, renews, hot,
           pg_relation_size('sim_jobs') / 1024,
           (SELECT sum(pg_relation_size(indexrelid)) FROM pg_index WHERE indrelid = 'sim_jobs'::regclass) / 1024,
           (extract(epoch FROM clock_timestamp() - started) * 1000)::bigint;
    COMMIT;
END $$;

-- 1) 현재 설계: fillfactor 100, EF 모델의 인덱스 그대로
CREATE TABLE sim_jobs (LIKE worker_job_executions INCLUDING ALL);
CALL sim_run('ff100 (current)', 300, 20, 200);
DROP TABLE sim_jobs;

-- 2) fillfactor 90
CREATE TABLE sim_jobs (LIKE worker_job_executions INCLUDING ALL) WITH (fillfactor = 90);
CALL sim_run('ff90', 300, 20, 200);
DROP TABLE sim_jobs;

-- 3) 2026-12 검토에서 제거한 만료 조회 인덱스를 되살린 경우, fillfactor 100
CREATE TABLE sim_jobs (LIKE worker_job_executions INCLUDING ALL);
CREATE INDEX ON sim_jobs (lease_expires_at, id) WHERE status = 'PROCESSING';
CALL sim_run('ff100 + removed lease index', 300, 20, 200);
DROP TABLE sim_jobs;

-- 4) 제거한 만료 조회 인덱스, fillfactor 90
CREATE TABLE sim_jobs (LIKE worker_job_executions INCLUDING ALL) WITH (fillfactor = 90);
CREATE INDEX ON sim_jobs (lease_expires_at, id) WHERE status = 'PROCESSING';
CALL sim_run('ff90 + removed lease index', 300, 20, 200);
DROP TABLE sim_jobs;

SELECT config, renews, hot, round(100.0 * hot / renews, 1) AS hot_pct, heap_kb, index_kb, ms FROM sim_results;

DROP TABLE sim_results;
DROP PROCEDURE sim_run(text, int, int, int);
