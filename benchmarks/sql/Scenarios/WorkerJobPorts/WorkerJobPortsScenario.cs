using System.Globalization;
using CloudSharp.Core.Abstractions.Persistence.Workers;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Domain.Workers;
using FluentResults;
using Microsoft.Extensions.DependencyInjection;

namespace CloudSharp.Benchmarks.Sql.Scenarios.WorkerJobPorts;

/// <summary>
/// 실행 이력 포트(RP-58~63)를 14일 보존 분량에서 측정한다. 이벤트 40만 건을 5개 그룹이 받아 약 110만 행이고,
/// 점유 그룹의 마지막 400개 이벤트에 해당하는 700행이 PROCESSING(그중 70행은 만료), 일부가 FAILED·DEAD다.
/// 쓰기 케이스는 의도한 경로(1행 변경, 충돌 0행)를 탔는지 확인한 뒤 롤백한다.
/// 2026-12 검토에서 갱신(RP-61)이 HOT update가 되도록 만료 조회 인덱스를 뺐다. 변형은 그 인덱스가 HOT을 막는 것을 다시 보여 준다.
/// [Worker Job Repository](../../../../docs/repositories/worker-job-repositories.md)
/// </summary>
internal sealed class WorkerJobPortsScenario : SqlBenchScenario
{
    private const string RemovedLeaseIndex = "tmp_worker_job_executions_lease_expires_at_id";
    private const string JobIdIndex = "IX_worker_job_executions_job_id";
    private const string KeyIndex = "IX_worker_job_executions_source_event_id_consumer_group";
    private const string StatusCompletedIndex = "IX_worker_job_executions_status_completed_at";

    private const string RewriteTableSql = """
        VACUUM FULL worker_job_executions;
        VACUUM (ANALYZE) worker_job_executions;
        """;

    private static readonly DateTimeOffset FirstStartedAt = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(5);

    public override string Name => "worker-job-ports";

    public override string Description =>
        "Job execution ports RP-58~63 on 14 days of history: 400k events in 5 consumer groups (1.1M rows), "
        + "700 PROCESSING (70 expired), FAILED and DEAD rows.";

    public override string SeedFile => "Scenarios/WorkerJobPorts/seed.sql";

    public override IReadOnlyDictionary<string, string> DefaultParameters { get; } = new Dictionary<string, string>
    {
        ["events"] = "400000",
    };

    public override void Define(ScenarioBuilder builder, ScenarioParameters parameters)
    {
        var events = parameters.GetInt64("events");
        var completedEvent = Odd(events / 2);
        var newEvent = events + 1_000;
        var activeEvent = Odd(events - 101);
        var expiredEvent = Odd(events - 1);
        var failedEvent = (events / 2 / 20_000 * 20_000) + 12;

        var activeLease = new JobLease(JobId(RowId(activeEvent, 5)), Attempt(activeEvent), Lease);

        // RP-58 조회. 모든 수신이 처음 부르는 경로다.
        builder.Port("rp-58-read-completed", "RP-58 ReadAsync: a SUCCEEDED file-analysis-metadata row",
                (services, ct) => Repository(services).ReadAsync(Key(completedEvent, "file-analysis-metadata"), ct)
                    .Require(read => read.Execution is not null, "expected an existing row"))
            .ExpectIndex(KeyIndex)
            .ExpectStatementCount(1);

        builder.Port("rp-58-read-missing", "RP-58 ReadAsync: first delivery, no row yet",
                (services, ct) => Repository(services).ReadAsync(Key(newEvent, "trash"), ct)
                    .Require(read => read.Execution is null, "expected no row"))
            .ExpectIndex(KeyIndex)
            .ExpectStatementCount(1);

        builder.PortInRollbackTransaction("rp-58-lock-and-read", "RP-58 LockAndReadAsync: notifications, first delivery",
                (services, ct) => Repository(services).LockAndReadAsync(Key(newEvent, "notifications"), ct)
                    .Require(read => read.Execution is null, "expected no row"))
            .ExpectStatementCount(2);

        // RP-59 알림 성공 이력 등록과 UnitOfWork 저장.
        builder.PortInRollbackTransaction("rp-59-stage-outcome", "RP-58 lock, RP-59 SUCCEEDED and save: notifications",
                (services, ct) => StageNotificationOutcomeAsync(services, Key(newEvent, "notifications"), newEvent, ct))
            .ExpectStatementCount(3);

        // RP-60 신규 등록과 인계.
        builder.PortInRollbackTransaction("rp-60-start", "RP-60 TryAcquireAsync Start: new trash job",
            (services, ct) => Repository(services).TryAcquireAsync(
                    new JobClaim.Start(Delivery(Key(newEvent, "trash"), newEvent, "TrashRequested"),
                        Guid.CreateVersion7(), Lease), ct)
                .Require(execution => execution is not null, "expected the insert to win"));

        builder.PortInRollbackTransaction("rp-60-start-conflict", "RP-60 TryAcquireAsync Start: key already recorded",
                (services, ct) => Repository(services).TryAcquireAsync(
                        new JobClaim.Start(
                            Delivery(Key(completedEvent, "file-analysis-metadata"), completedEvent, "FileAnalysisPlanned"),
                            Guid.CreateVersion7(), Lease), ct)
                .Require(execution => execution is null, "expected ON CONFLICT DO NOTHING"));

        builder.PortInRollbackTransaction("rp-60-take-over", "RP-60 TryAcquireAsync TakeOver: expired thumbnail lease",
            (services, ct) => Repository(services).TryAcquireAsync(
                    new JobClaim.TakeOver(
                        Delivery(Key(expiredEvent, "file-analysis-thumbnail"), expiredEvent, "FileAnalysisPlanned"),
                        JobId(RowId(expiredEvent, 4)), Attempt(expiredEvent), StartedAt(expiredEvent) + Lease, Lease), ct)
                .Require(execution => execution is not null, "expected the take-over to win"));

        // RP-61 갱신. 점유 중인 작업마다 갱신 간격으로 반복되는, 가장 잦은 쓰기다.
        builder.PortInRollbackTransaction("rp-61-renew", "RP-61 TryRenewAsync: active malware-scan lease",
                (services, ct) => Repository(services).TryRenewAsync(activeLease, ct)
                    .Require(renewed => renewed, "expected one renewed row"))
            .ExpectIndex(JobIdIndex);

        // RP-62 확정.
        builder.PortInRollbackTransaction("rp-62-succeed", "RP-62 TryFinishAsync Succeeded: active malware-scan lease",
                (services, ct) => Repository(services).TryFinishAsync(
                        new JobCompletion.Succeeded(activeLease, """{"verdict":"PASSED"}"""), ct)
                    .Require(execution => execution is not null, "expected one finished row"))
            .ExpectIndex(JobIdIndex);

        builder.PortInRollbackTransaction("rp-62-fail", "RP-62 TryFinishAsync Failed: active malware-scan lease",
                (services, ct) => Repository(services).TryFinishAsync(
                        new JobCompletion.Failed(activeLease, Guid.CreateVersion7(), "JOB_PROCESSING_FAILED"), ct)
                    .Require(execution => execution is not null, "expected one finished row"))
            .ExpectIndex(JobIdIndex);

        // RP-63 격리 완료.
        builder.PortInRollbackTransaction("rp-63-confirm-dead", "RP-63 TryConfirmDeadAsync: FAILED trash job",
                (services, ct) => Repository(services).TryConfirmDeadAsync(
                        new JobDeadConfirmation(JobId(RowId(failedEvent, 2)), Attempt(failedEvent),
                            FailureId(RowId(failedEvent, 2)), "1764547200000-9"), ct)
                .Require(confirmed => confirmed, "expected one DEAD row"));

        // 저장소 밖 참고 SQL. ADR 운영 지표 "점유가 만료된 실행 수"다. clock_timestamp()는 인덱스 조건이 될 수 없으므로
        // (status, completed_at)으로 PROCESSING 행만 읽고 만료 여부는 필터로 거른다.
        builder.Sql("ops-expired-leases", "ADR metric: PROCESSING rows whose lease has expired (not a repository query)",
                "SELECT count(*) FROM worker_job_executions WHERE status = 'PROCESSING' AND lease_expires_at <= clock_timestamp()")
            .ExpectIndex(StatusCompletedIndex);

        // seed와 VACUUM 직후에는 페이지가 꽉 차 있어 RP-61의 새 버전이 다른 페이지로 간다. 정상 상태에서는 pruning이 자리를 만들어
        // fillfactor 100에서도 갱신의 99.9%가 HOT였다(renew-hot-simulation.sql). 두 변형은 페이지에 자리를 준 뒤 HOT 여부를 비교한다.
        builder.Variant("spare-page-room",
            "rewrite the table with fillfactor 90 so the packed seed pages have room: RP-61 and the take-over are HOT updates",
            apply: "ALTER TABLE worker_job_executions SET (fillfactor = 90);\n" + RewriteTableSql,
            revert: "ALTER TABLE worker_job_executions RESET (fillfactor);\n" + RewriteTableSql,
            analyzeAfterApply: false);

        // 2026-12 검토에서 제거한 만료 조회 인덱스. 자리가 있어도 lease_expires_at이 인덱스 키라서 HOT update가 되지 않는다.
        builder.Variant("removed-lease-index",
            "re-add the removed (lease_expires_at, id) WHERE PROCESSING index, with fillfactor 90 room: RP-61 is no longer HOT",
            apply: $"""
                ALTER TABLE worker_job_executions SET (fillfactor = 90);
                {RewriteTableSql}
                CREATE INDEX "{RemovedLeaseIndex}" ON worker_job_executions (lease_expires_at, id) WHERE status = 'PROCESSING';
                """,
            revert: $"""
                DROP INDEX "{RemovedLeaseIndex}";
                ALTER TABLE worker_job_executions RESET (fillfactor);
                {RewriteTableSql}
                """,
            analyzeAfterApply: false);
    }

    private static IJobExecutionRepository Repository(IServiceProvider services) =>
        services.GetRequiredService<IJobExecutionRepository>();

    /// <summary>WK-01 한 트랜잭션 경로: 잠금 조회 → 이력이 없으면 성공 이력 등록 → UnitOfWork 저장.</summary>
    private static async Task<Result> StageNotificationOutcomeAsync(
        IServiceProvider services, JobExecutionKey key, long eventNumber, CancellationToken cancellationToken)
    {
        var repository = Repository(services);
        var read = await repository.LockAndReadAsync(key, cancellationToken)
            .Require(value => value.Execution is null, "expected no row");
        if (read.IsFailed)
        {
            return read.ToResult();
        }

        var now = DateTimeOffset.UtcNow;
        var execution = WorkerJobExecution.RecordTransactional(
            Delivery(key, eventNumber, "FileUploaded"), Guid.CreateVersion7(now), now, now).Value;
        var staged = await repository.StageOutcomeAsync(execution, cancellationToken);
        if (staged.IsFailed)
        {
            return staged;
        }

        return (await services.GetRequiredService<IUnitOfWork>().SaveChangesAsync(cancellationToken)).ToResult();
    }

    private static long Odd(long value) => value % 2 == 1 ? value : value - 1;

    /// <summary>seed.sql과 같은 행 ID다.</summary>
    private static long RowId(long eventNumber, int group) => (eventNumber * 8) + group;

    /// <summary>seed.sql의 점유 그룹 회차 규칙이다.</summary>
    private static int Attempt(long eventNumber) => eventNumber % 50 == 0 ? 2 : 1;

    private static DateTimeOffset StartedAt(long eventNumber) => FirstStartedAt.AddSeconds(eventNumber * 3);

    private static JobExecutionKey Key(long eventNumber, string group) => new(Uuid("8000", eventNumber), group);

    private static JobDelivery Delivery(JobExecutionKey key, long eventNumber, string jobType) =>
        new(key, string.Create(CultureInfo.InvariantCulture, $"{1764547200000 + (eventNumber * 3000)}-1"),
            "worker-sqlbench", jobType, 1);

    private static Guid JobId(long rowId) => Uuid("9000", rowId);

    private static Guid FailureId(long rowId) => Uuid("a000", rowId);

    private static Guid Uuid(string group, long value) =>
        Guid.Parse(string.Create(CultureInfo.InvariantCulture, $"00000000-0000-7000-{group}-{value:x12}"));
}

file static class PortAssertions
{
    /// <summary>포트가 성공했고 의도한 경로(행 변경, 충돌 등)를 탔는지 확인한다. 아니면 케이스 오류로 남긴다.</summary>
    public static async Task<Result<T>> Require<T>(this Task<Result<T>> call, Func<T, bool> predicate, string expectation)
    {
        var result = await call;
        if (result.IsSuccess && !predicate(result.Value))
        {
            throw new SqlBenchException($"The port did not take the measured path: {expectation}.");
        }

        return result;
    }
}
