using CloudSharp.Core.Abstractions.Persistence.Workers;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Workers;
using CloudSharp.Infrastructure.Persistence.Entities;
using Dapper;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Workers;

// RP-58 ReadAsync: 키 조회, 상태 이름 매핑, ObservedAt의 DB 시각, 잘못된 저장값과 가용성 오류.
public sealed partial class JobExecutionRepositoryIntegrationTests
{
    /// <summary>DB 제약은 지키지만 도메인으로 복원할 수 없는 저장값이다.</summary>
    public enum CorruptRow
    {
        ArrayResultJson,
        UuidV4JobId,
        UnknownStatusLabel,
    }

    [Test]
    public async Task ReadAsync_RP_58_DB_01_StoredStatuses_ShouldRestoreEveryColumnByName()
    {
        var trashStarted = JobExecutionTestValues.BaseTime;
        var processingKey = JobExecutionTestValues.TrashKey(JobExecutionTestValues.PublicId(1));
        var succeededKey = JobExecutionTestValues.TrashKey(JobExecutionTestValues.PublicId(2));
        var failedKey = JobExecutionTestValues.NotificationKey(JobExecutionTestValues.PublicId(3));
        var deadKey = JobExecutionTestValues.NotificationKey(JobExecutionTestValues.PublicId(4));
        var processing = JobExecutionSeeds.Processing(
            processingKey,
            JobExecutionTestValues.PublicId(11),
            trashStarted,
            trashStarted.AddSeconds(70),
            trashStarted.AddSeconds(130),
            attempt: 2,
            consumerName: "trash-w2",
            sourceStreamId: JobExecutionTestValues.TrashNextMessageId);
        var succeeded = JobExecutionSeeds.Succeeded(
            succeededKey,
            JobExecutionTestValues.PublicId(12),
            JobExecutionTestValues.BaseTime.AddSeconds(1),
            JobExecutionTestValues.BaseTime.AddSeconds(6),
            JobExecutionTestValues.BaseTime.AddSeconds(11),
            """{"status":"done","count":2,"items":[{"id":1,"tags":["a","b"]},{"id":2}],"nested":{"ok":true}}""");
        var failed = JobExecutionSeeds.Failed(
            failedKey,
            JobExecutionTestValues.PublicId(13),
            JobExecutionTestValues.PublicId(31),
            JobExecutionTestValues.BaseTime.AddSeconds(2),
            JobExecutionTestValues.BaseTime.AddSeconds(2),
            JobExecutionTestValues.BaseTime.AddSeconds(7),
            JobExecutionTestValues.DefaultFailureCode,
            consumerName: JobExecutionTestValues.NotificationConsumer,
            jobType: JobExecutionTestValues.NotificationJobType,
            jobVersion: JobExecutionTestValues.NotificationJobVersion);
        var dead = JobExecutionSeeds.Dead(
            deadKey,
            JobExecutionTestValues.PublicId(14),
            JobExecutionTestValues.PublicId(32),
            JobExecutionTestValues.LegacyDeadLetterId,
            JobExecutionTestValues.BaseTime.AddSeconds(3),
            JobExecutionTestValues.BaseTime.AddSeconds(3),
            JobExecutionTestValues.BaseTime.AddSeconds(8),
            "JOB_SCHEMA_UNSUPPORTED",
            consumerName: JobExecutionTestValues.NotificationConsumer,
            jobType: JobExecutionTestValues.NotificationJobType,
            jobVersion: JobExecutionTestValues.NotificationJobVersion);

        var seeded = new[]
        {
            (processingKey, await database!.SeedAsync(processing)),
            (succeededKey, await database!.SeedAsync(succeeded)),
            (failedKey, await database!.SeedAsync(failed)),
            (deadKey, await database!.SeedAsync(dead)),
        };

        await using var scope = database!.CreateScope();
        using var recorder = new NpgsqlCommandRecorder();
        var restored = new List<WorkerJobExecution>();

        foreach (var (key, row) in seeded)
        {
            recorder.Clear();
            var first = await PortCall.CaptureAsync(ct => scope.Executions.ReadAsync(key, ct));
            Assert.That(recorder.CommandCount, Is.EqualTo(1), $"ReadAsync {key} command count");
            recorder.Clear();
            var second = await PortCall.CaptureAsync(ct => scope.Executions.ReadAsync(key, ct));
            Assert.That(recorder.CommandCount, Is.EqualTo(1), $"ReadAsync {key} command count");

            var firstRead = first.Value();
            var secondRead = second.Value();
            Assert.That(firstRead.Execution, Is.Not.Null);
            Assert.That(secondRead.Execution, Is.Not.Null);
            JobExecutionTestAssertions.AssertMatchesRow(firstRead.Execution!, row);
            JobExecutionTestAssertions.AssertMatchesRow(secondRead.Execution!, row);
            Assert.That(secondRead.Execution, Is.Not.SameAs(firstRead.Execution));
            Assert.That(firstRead.Execution!.Status,
                Is.EqualTo(JobExecutionStatusLabels.ToDomain(row.Status)));
            restored.Add(firstRead.Execution);
        }

        Assert.Multiple(() =>
        {
            Assert.That(restored.Select(execution => execution.Status), Is.EquivalentTo(new[]
            {
                JobExecutionStatus.Processing,
                JobExecutionStatus.Succeeded,
                JobExecutionStatus.Failed,
                JobExecutionStatus.Dead,
            }));
            Assert.That(restored[0].Lease,
                Is.EqualTo(new JobLease(processing.JobId, 2, TimeSpan.FromSeconds(60))));
            Assert.That(restored.Skip(1).Select(execution => execution.LeaseExpiresAt), Is.All.Null);
            Assert.That(restored.Skip(1).Select(execution => execution.Lease), Is.All.Null);
            Assert.That(scope.Context.ChangeTracker.Entries<WorkerJobExecutionEntity>(), Is.Empty);
            Assert.That(scope.Context.ChangeTracker.Entries(), Is.Empty);
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ReadAsync_RP_58_DB_02_MissingKey_ShouldReturnNullWithStatementTime(bool withinTransaction)
    {
        var eventId = JobExecutionTestValues.PublicId(1);
        var missingKey = JobExecutionTestValues.TrashKey(eventId);
        var fileAnalysisKey = new JobExecutionKey(eventId, JobExecutionTestValues.FileAnalysisGroup);
        var otherTrashKey = JobExecutionTestValues.TrashKey(JobExecutionTestValues.PublicId(2));
        var started = JobExecutionTestValues.BaseTime;
        var fileRow = await database!.SeedAsync(JobExecutionSeeds.Processing(
            fileAnalysisKey,
            JobExecutionTestValues.PublicId(11),
            started,
            JobExecutionTestValues.BaseTime.AddSeconds(30),
            JobExecutionTestValues.BaseTime.AddMinutes(2),
            consumerName: "file-analysis-w1",
            jobType: "FileCreated",
            jobVersion: 1));
        var trashRow = await database.SeedAsync(JobExecutionSeeds.Processing(
            otherTrashKey,
            JobExecutionTestValues.PublicId(12),
            started,
            JobExecutionTestValues.BaseTime.AddSeconds(30),
            JobExecutionTestValues.BaseTime.AddMinutes(2)));

        await using var scope = database.CreateScope();
        await using var observer = await database.OpenConnectionAsync();
        Captured<JobExecutionRead> missingCall = null!;
        Captured<JobExecutionRead> existingCall = null!;
        DateTimeOffset before = default;
        DateTimeOffset after = default;

        Assert.That(await database.CountRowsForKeyAsync(missingKey), Is.Zero);

        if (withinTransaction)
        {
            var executed = await scope.Executor.ExecuteAsync(async ct =>
            {
                await scope.Context.Database.ExecuteSqlRawAsync("SELECT pg_sleep(0.2)", ct);
                before = await JobExecutionTestDatabase.GetDatabaseTimeAsync(observer, ct);
                missingCall = await PortCall.CaptureAsync(
                    token => scope.Executions.ReadAsync(missingKey, token), ct);
                existingCall = await PortCall.CaptureAsync(
                    token => scope.Executions.ReadAsync(fileAnalysisKey, token), ct);
                after = await JobExecutionTestDatabase.GetDatabaseTimeAsync(observer, ct);
                return missingCall.Result is { IsSuccess: true } && existingCall.Result is { IsSuccess: true }
                    ? PortCall.Commit()
                    : PortCall.Rollback();
            }, System.Data.IsolationLevel.ReadCommitted);
            Assert.That(executed.IsSuccess, Is.True, executed.ToString());
        }
        else
        {
            before = await JobExecutionTestDatabase.GetDatabaseTimeAsync(observer);
            missingCall = await PortCall.CaptureAsync(token => scope.Executions.ReadAsync(missingKey, token));
            existingCall = await PortCall.CaptureAsync(token => scope.Executions.ReadAsync(fileAnalysisKey, token));
            after = await JobExecutionTestDatabase.GetDatabaseTimeAsync(observer);
        }

        var missing = missingCall.Value();
        var existing = existingCall.Value();
        Assert.Multiple(() =>
        {
            Assert.That(missing.Execution, Is.Null);
            Assert.That(existing.Execution, Is.Not.Null);
        });
        JobExecutionTestAssertions.AssertMatchesRow(existing.Execution!, fileRow);
        Assert.That(existing.Execution!.JobId, Is.Not.EqualTo(trashRow.JobId));
        JobExecutionTestAssertions.AssertTimestampInRange(
            missing.ObservedAt, before, after, "missing ObservedAt");
        JobExecutionTestAssertions.AssertTimestampInRange(
            existing.ObservedAt, before, after, "existing ObservedAt");
        Assert.That(missing.ObservedAt, Is.Not.EqualTo(JobExecutionTestDatabase.ClockNow));
    }

    [TestCase(CorruptRow.ArrayResultJson)]
    [TestCase(CorruptRow.UuidV4JobId)]
    [TestCase(CorruptRow.UnknownStatusLabel)]
    public async Task ReadAsync_RP_58_DB_03_CorruptRow_ShouldPropagateException(CorruptRow row)
    {
        var started = JobExecutionTestValues.BaseTime;
        var key = JobExecutionTestValues.TrashKey(JobExecutionTestValues.PublicId(1));
        if (row == CorruptRow.UnknownStatusLabel)
        {
            // ADD VALUE는 되돌릴 수 없으므로 이 케이스만의 DB에 추가한다.
            await using var unknown = new JobExecutionTestDatabase("cloudsharp_job_execution_unknown_status");
            await unknown.StartAsync();
            await using (var sql = await unknown.OpenConnectionAsync())
            {
                await sql.ExecuteAsync("ALTER TYPE worker_execution_status_t ADD VALUE 'UNMAPPED_STATUS'");
                await sql.ExecuteAsync("""
                    INSERT INTO worker_job_executions
                        (job_id, source_event_id, consumer_group, source_stream_id, job_type, job_version,
                         status, consumer_name, attempt, started_at, heartbeat_at, completed_at)
                    VALUES
                        (@JobId, @SourceEventId, @ConsumerGroup, @SourceStreamId, @JobType, @JobVersion,
                         'UNMAPPED_STATUS'::worker_execution_status_t, @ConsumerName, 1,
                         @StartedAt, @HeartbeatAt, @CompletedAt);
                    """, new
                {
                    JobId = JobExecutionTestValues.PublicId(11),
                    SourceEventId = key.SourceEventId,
                    ConsumerGroup = key.ConsumerGroup,
                    SourceStreamId = JobExecutionTestValues.TrashMessageId,
                    JobType = JobExecutionTestValues.TrashJobType,
                    JobVersion = JobExecutionTestValues.TrashJobVersion,
                    ConsumerName = JobExecutionTestValues.TrashConsumer,
                    StartedAt = started,
                    HeartbeatAt = started.AddSeconds(5),
                    CompletedAt = started.AddSeconds(10),
                });
            }

            await using var unknownScope = unknown.CreateScope();
            var unknownCall = await PortCall.CaptureAsync(
                ct => unknownScope.Executions.ReadAsync(key, ct));
            unknownCall.RequireException<InvalidOperationException>();
            return;
        }

        var seed = row switch
        {
            CorruptRow.ArrayResultJson => JobExecutionSeeds.Succeeded(
                key,
                JobExecutionTestValues.PublicId(11),
                started,
                started.AddSeconds(5),
                started.AddSeconds(10),
                "[1,2,3]"),
            CorruptRow.UuidV4JobId => JobExecutionSeeds.Succeeded(
                key,
                Guid.NewGuid(),
                started,
                started.AddSeconds(5),
                started.AddSeconds(10),
                """{"ok":true}"""),
            _ => throw new ArgumentOutOfRangeException(nameof(row), row, null),
        };
        await database!.SeedAsync(seed);
        await using var scope = database.CreateScope();
        var call = await PortCall.CaptureAsync(token => scope.Executions.ReadAsync(key, token));
        call.RequireException<ArgumentException>();
    }

    [TestCase(CallInterruption.Cancel)]
    [TestCase(CallInterruption.TerminateSession)]
    public async Task ReadAsync_RP_58_DB_04_InterruptedWhileBlocked_ShouldNotReturnMissingRow(
        CallInterruption interruption)
    {
        var key = JobExecutionTestValues.TrashKey(JobExecutionTestValues.PublicId(1));
        var started = JobExecutionTestValues.BaseTime;
        await database!.SeedAsync(JobExecutionSeeds.Processing(
            key,
            JobExecutionTestValues.PublicId(11),
            started,
            started.AddSeconds(30),
            started.AddMinutes(2)));
        var tableLock = await JobExecutionTestLocking.HoldTableLockAsync(database);
        await using var scope = database.CreateScope();
        await using var observer = await database.OpenConnectionAsync();
        using var cancellation = new CancellationTokenSource();
        Task<Captured<JobExecutionRead>>? callTask = null;
        try
        {
            var backendPid = await scope.GetBackendPidAsync();
            callTask = PortCall.CaptureAsync(
                ct => scope.Executions.ReadAsync(key, ct), cancellation.Token);
            var waiter = new PendingCall<JobExecutionRead>(backendPid, callTask);
            await JobExecutionTestLocking.WaitUntilBlockedByAsync(observer, waiter, tableLock.BackendPid);

            if (interruption == CallInterruption.Cancel)
            {
                await cancellation.CancelAsync();
                var captured = await callTask.WaitAsync(JobExecutionTestDatabase.Timeout);
                captured.RequireException<OperationCanceledException>(exact: false);
            }
            else
            {
                await JobExecutionTestLocking.TerminateSessionAsync(observer, backendPid);
                var captured = await callTask.WaitAsync(JobExecutionTestDatabase.Timeout);
                captured.RequireErrorCode(ErrorCodes.Common.DependencyUnavailable);
            }
        }
        finally
        {
            await cancellation.CancelAsync();
            await tableLock.DisposeAsync();
            if (callTask is not null)
            {
                try
                {
                    await callTask.WaitAsync(JobExecutionTestDatabase.Timeout);
                }
                catch (Exception)
                {
                    // 테스트가 이미 실패한 뒤의 정리다.
                }
            }
        }
    }
}
