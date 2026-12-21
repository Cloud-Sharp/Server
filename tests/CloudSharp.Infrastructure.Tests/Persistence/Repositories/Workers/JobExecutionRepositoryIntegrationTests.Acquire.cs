using System.Data;
using System.Text.RegularExpressions;
using CloudSharp.Core.Abstractions.Persistence.Workers;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Workers;
using Dapper;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Workers;

// RP-60 TryAcquireAsync: lease 스키마, 신규 등록과 만료 인계, 경합의 null, 트랜잭션 유지, 점유 기간 정밀도.
// RP-60-DB-02(기존 DB 전환 스크립트)는 구현 범위에서 제외해 명세에서 삭제했다.
public sealed partial class JobExecutionRepositoryIntegrationTests
{
    /// <summary>Start가 만나는 같은 키의 기존 행이다.</summary>
    public enum ExistingExecution
    {
        ActiveProcessing,
        ExpiredProcessing,
        Succeeded,
        Failed,
        Dead,
    }

    /// <summary>TakeOver 조건이 맞지 않는 행이나 입력이다.</summary>
    public enum TakeOverMismatch
    {
        LeaseActive,
        AttemptAdvanced,
        ExpiryDiffers,
        Succeeded,
        Failed,
        Dead,
        UnknownJobId,
        OtherKeyJobId,
    }

    /// <summary>null로 바꾸지 않고 전파할 실패다.</summary>
    public enum AcquireFailure
    {
        StartCanceled,
        StartSessionTerminated,
        TakeOverCanceled,
        TakeOverSessionTerminated,
        JobIdConflict,
    }

    [Test]
    public async Task TryAcquireAsync_RP_60_DB_01_Schema_ShouldRequireLeaseOnlyForProcessing()
    {
        await using var sql = await database!.OpenConnectionAsync();
        var started = JobExecutionTestValues.BaseTime;
        JobExecutionSeed InvalidSeed(int index, string status, Guid? failureId, string? errorCode, string? dlq, DateTimeOffset? lease, DateTimeOffset? completed)
        {
            return new JobExecutionSeed(
                JobExecutionTestValues.PublicId(100 + index),
                JobExecutionTestValues.PublicId(200 + index),
                JobExecutionTestValues.TrashGroup,
                JobExecutionTestValues.TrashMessageId,
                JobExecutionTestValues.TrashJobType,
                JobExecutionTestValues.TrashJobVersion,
                status,
                JobExecutionTestValues.TrashConsumer,
                1,
                failureId,
                dlq,
                null,
                errorCode,
                started,
                started.AddSeconds(5),
                lease,
                completed);
        }

        var failureId = JobExecutionTestValues.PublicId(31);
        var invalidSeeds = new[]
        {
            InvalidSeed(1, JobExecutionStatusLabels.Processing, null, null, null, null, null),
            InvalidSeed(2, JobExecutionStatusLabels.Succeeded, null, null, null, started.AddMinutes(1), started.AddSeconds(10)),
            InvalidSeed(3, JobExecutionStatusLabels.Failed, failureId, JobExecutionTestValues.DefaultFailureCode, null,
                started.AddMinutes(1), started.AddSeconds(10)),
            InvalidSeed(4, JobExecutionStatusLabels.Dead, JobExecutionTestValues.PublicId(32),
                JobExecutionTestValues.DefaultFailureCode, JobExecutionTestValues.LegacyDeadLetterId,
                started.AddMinutes(1), started.AddSeconds(10)),
        };

        foreach (var seed in invalidSeeds)
        {
            var exception = Assert.ThrowsAsync<PostgresException>(async () =>
                await JobExecutionTestDatabase.InsertRowAsync(sql, seed));
            Assert.Multiple(() =>
            {
                Assert.That(exception!.SqlState, Is.EqualTo(PostgresErrorCodes.CheckViolation));
                Assert.That(exception.ConstraintName, Is.EqualTo("ck_worker_job_executions_lease"));
            });
        }

        var validSeed = InvalidSeed(5, JobExecutionStatusLabels.Succeeded, null, null, null, null, started.AddSeconds(10));
        var validId = await JobExecutionTestDatabase.InsertRowAsync(sql, validSeed);
        Assert.That(validId, Is.GreaterThan(0));
        var rows = await database.ReadRowsAsync();
        Assert.That(rows, Has.Count.EqualTo(1));
        JobExecutionTestAssertions.AssertRowsEqual(validSeed.ToRow(validId), rows[0]);

        var indexDefinitions = (await sql.QueryAsync<string>("""
            SELECT indexdef FROM pg_indexes
            WHERE schemaname = current_schema() AND tablename = 'worker_job_executions'
            """)).Select(def => Regex.Replace(def.Replace("\"", string.Empty), @"\s+", " ").ToLowerInvariant()).ToArray();
        Assert.Multiple(() =>
        {
            Assert.That(indexDefinitions.Any(def =>
                def.Contains("(lease_expires_at, id)") && def.Contains("where") && def.Contains("processing")),
                Is.True, string.Join(Environment.NewLine, indexDefinitions));
            Assert.That(indexDefinitions.Any(def => def.Contains("(status, heartbeat_at, id)")),
                Is.False, string.Join(Environment.NewLine, indexDefinitions));
        });
    }

    [Test]
    public async Task TryAcquireAsync_RP_60_DB_03_WithoutActiveTransaction_ShouldThrowWithoutRow()
    {
        var key = JobExecutionTestValues.TrashKey(JobExecutionTestValues.PublicId(1));
        var claim = JobExecutionTestValues.Start(
            JobExecutionTestValues.TrashDelivery(key), JobExecutionTestValues.PublicId(11));
        await using var scope = database!.CreateScope();

        var call = await PortCall.CaptureAsync(ct => scope.Executions.TryAcquireAsync(claim, ct));

        call.RequireException<InvalidOperationException>();
        Assert.That(await database.CountRowsForKeyAsync(key), Is.Zero);
    }

    [Test]
    public async Task TryAcquireAsync_RP_60_DB_04_Start_ShouldInsertProcessingWithStatementTimeLease()
    {
        var key = JobExecutionTestValues.TrashKey(JobExecutionTestValues.PublicId(1));
        var jobId = JobExecutionTestValues.PublicId(11);
        var delivery = JobExecutionTestValues.TrashDelivery(key);
        var claim = JobExecutionTestValues.Start(delivery, jobId);
        var outboxBefore = await database!.CountOutboxRowsAsync();

        await using var scope = database.CreateScope();
        await using var scopeB = database.CreateScope();
        await using var observer = await database.OpenConnectionAsync();
        Captured<WorkerJobExecution?> acquireCall = null!;
        Captured<JobExecutionRead> sameReadCall = null!;
        Captured<JobExecutionRead> bReadCall = null!;
        JobExecutionRow? observerBeforeCommit = null;
        DateTimeOffset before = default;
        DateTimeOffset after = default;

        var executed = await scope.Executor.ExecuteAsync(async ct =>
        {
            await scope.Context.Database.ExecuteSqlRawAsync("SELECT pg_sleep(0.2)", ct);
            before = await JobExecutionTestDatabase.GetDatabaseTimeAsync(observer, ct);
            acquireCall = await PortCall.CaptureAsync(
                token => scope.Executions.TryAcquireAsync(claim, token), ct);
            after = await JobExecutionTestDatabase.GetDatabaseTimeAsync(observer, ct);
            if (acquireCall.Result is not { IsSuccess: true, Value: not null })
            {
                return PortCall.Rollback();
            }

            sameReadCall = await PortCall.CaptureAsync(
                token => scope.Executions.ReadAsync(key, token), ct);
            observerBeforeCommit = await JobExecutionTestDatabase.FindRowAsync(
                observer, key, cancellationToken: ct);
            bReadCall = await PortCall.CaptureAsync(
                token => scopeB.Executions.ReadAsync(key, token), ct);
            return sameReadCall.Result is { IsSuccess: true } && bReadCall.Result is { IsSuccess: true }
                ? PortCall.Commit()
                : PortCall.Rollback();
        }, IsolationLevel.ReadCommitted);
        Assert.That(executed.IsSuccess, Is.True, executed.ToString());

        var acquired = acquireCall.Value();
        Assert.That(acquired, Is.Not.Null);
        var execution = acquired!;
        var t = execution.StartedAt;
        Assert.Multiple(() =>
        {
            Assert.That(execution.Id, Is.GreaterThan(0));
            Assert.That(execution.JobId, Is.EqualTo(jobId));
            Assert.That(execution.Key, Is.EqualTo(key));
            Assert.That(execution.Delivery, Is.EqualTo(delivery));
            Assert.That(execution.Status, Is.EqualTo(JobExecutionStatus.Processing));
            Assert.That(execution.Attempt, Is.EqualTo(1));
            Assert.That(execution.CompletedAt, Is.Null);
            Assert.That(execution.ResultJson, Is.Null);
            Assert.That(execution.FailureId, Is.Null);
            Assert.That(execution.LastErrorCode, Is.Null);
            Assert.That(execution.DlqMessageId, Is.Null);
            Assert.That(execution.StartedAt, Is.EqualTo(execution.HeartbeatAt));
            Assert.That(execution.LeaseExpiresAt, Is.EqualTo(t.AddSeconds(60)));
            Assert.That(execution.Lease, Is.EqualTo(new JobLease(jobId, 1, TimeSpan.FromSeconds(60))));
        });
        JobExecutionTestAssertions.AssertTimestampInRange(t, before, after, "StartedAt");

        var sameRead = sameReadCall.Value();
        Assert.That(sameRead.Execution, Is.Not.Null);
        JobExecutionTestAssertions.AssertEquivalentExecution(execution, sameRead.Execution!);
        Assert.Multiple(() =>
        {
            Assert.That(observerBeforeCommit, Is.Null);
            Assert.That(bReadCall.Value().Execution, Is.Null);
        });

        var row = await database.FindRowAsync(key);
        Assert.That(row, Is.Not.Null);
        JobExecutionTestAssertions.AssertMatchesRow(execution, row!);

        await using var readerScope = database.CreateScope();
        var readerCall = await PortCall.CaptureAsync(ct => readerScope.Executions.ReadAsync(key, ct));
        var reader = readerCall.Value();
        Assert.That(reader.Execution, Is.Not.Null);
        JobExecutionTestAssertions.AssertEquivalentExecution(execution, reader.Execution!);
        JobExecutionTestAssertions.AssertMatchesRow(reader.Execution!, row!);
        Assert.That(await database.CountOutboxRowsAsync(), Is.EqualTo(outboxBefore));
    }

    [TestCase(ExistingExecution.ActiveProcessing)]
    [TestCase(ExistingExecution.ExpiredProcessing)]
    [TestCase(ExistingExecution.Succeeded)]
    [TestCase(ExistingExecution.Failed)]
    [TestCase(ExistingExecution.Dead)]
    public async Task TryAcquireAsync_RP_60_DB_05_StartOnExistingKey_ShouldReturnNullAndKeepTransactionUsable(
        ExistingExecution existing)
    {
        var key = JobExecutionTestValues.TrashKey(JobExecutionTestValues.PublicId(1));
        var existingJobId = JobExecutionTestValues.PublicId(11);
        var newJobId = JobExecutionTestValues.PublicId(12);
        var existingRow = await SeedExistingExecutionAsync(key, existingJobId, existing);
        var claim = JobExecutionTestValues.Start(
            JobExecutionTestValues.TrashDelivery(key), newJobId);

        await using var scope = database!.CreateScope();
        Captured<WorkerJobExecution?> acquireCall = null!;
        Captured<JobExecutionRead> readCall = null!;
        var executed = await scope.Executor.ExecuteAsync(async ct =>
        {
            acquireCall = await PortCall.CaptureAsync(
                token => scope.Executions.TryAcquireAsync(claim, token), ct);
            readCall = await PortCall.CaptureAsync(
                token => scope.Executions.ReadAsync(key, token), ct);
            return acquireCall.Result is { IsSuccess: true } && readCall.Result is { IsSuccess: true }
                ? PortCall.Commit()
                : PortCall.Rollback();
        }, IsolationLevel.ReadCommitted);
        Assert.That(executed.IsSuccess, Is.True, executed.ToString());

        Assert.That(acquireCall.Value(), Is.Null);
        var read = readCall.Value();
        Assert.That(read.Execution, Is.Not.Null);
        JobExecutionTestAssertions.AssertMatchesRow(read.Execution!, existingRow);

        var rows = await database.ReadRowsAsync();
        Assert.Multiple(() =>
        {
            Assert.That(rows, Has.Count.EqualTo(1));
            Assert.That(rows[0].JobId, Is.EqualTo(existingJobId));
        });
        JobExecutionTestAssertions.AssertRowsEqual(existingRow, rows[0]);
        Assert.That(await database.CountRowsForJobIdAsync(newJobId), Is.Zero);
    }

    [TestCase(TransactionEnding.Commit)]
    [TestCase(TransactionEnding.Rollback)]
    public async Task TryAcquireAsync_RP_60_DB_06_ConcurrentStart_ShouldLetOneAttemptWin(TransactionEnding firstEnding)
    {
        var key = JobExecutionTestValues.TrashKey(JobExecutionTestValues.PublicId(1));
        var jobIdA = JobExecutionTestValues.PublicId(11);
        var jobIdB = JobExecutionTestValues.PublicId(12);
        var delivery = JobExecutionTestValues.TrashDelivery(key);
        var claimA = JobExecutionTestValues.Start(delivery, jobIdA);
        var claimB = JobExecutionTestValues.Start(delivery, jobIdB);

        await using var scopeA = database!.CreateScope();
        await using var scopeB = database.CreateScope();
        await using var observer = await database.OpenConnectionAsync();
        var heldA = await JobExecutionTestLocking.BeginTransactionAsync(scopeA);
        HeldJobTransaction? heldB = null;
        PendingCall<WorkerJobExecution?>? pendingB = null;
        try
        {
            var aCall = await PortCall.CaptureAsync(
                ct => scopeA.Executions.TryAcquireAsync(claimA, ct));
            var aExecution = aCall.Value();
            Assert.That(aExecution, Is.Not.Null);
            Assert.That(aExecution!.JobId, Is.EqualTo(jobIdA));

            heldB = await JobExecutionTestLocking.BeginTransactionAsync(scopeB);
            pendingB = JobExecutionTestLocking.StartCall(
                heldB.BackendPid, ct => scopeB.Executions.TryAcquireAsync(claimB, ct));
            await JobExecutionTestLocking.WaitUntilBlockedByAsync(observer, pendingB, heldA.BackendPid);

            await heldA.EndAsync(firstEnding);

            var bCall = await pendingB.Task.WaitAsync(JobExecutionTestDatabase.Timeout);
            Captured<JobExecutionRead> readCall = null!;
            if (firstEnding == TransactionEnding.Commit)
            {
                Assert.That(bCall.Value(), Is.Null);
                readCall = await PortCall.CaptureAsync(
                    ct => scopeB.Executions.ReadAsync(key, ct));
            }
            else
            {
                var bExecution = bCall.Value();
                Assert.That(bExecution, Is.Not.Null);
                Assert.Multiple(() =>
                {
                    Assert.That(bExecution!.JobId, Is.EqualTo(jobIdB));
                    Assert.That(bExecution.Attempt, Is.EqualTo(1));
                    Assert.That(bExecution.Status, Is.EqualTo(JobExecutionStatus.Processing));
                });
                readCall = await PortCall.CaptureAsync(
                    ct => scopeB.Executions.ReadAsync(key, ct));
            }

            await heldB.CommitAsync();

            var read = readCall.Value();
            Assert.That(read.Execution, Is.Not.Null);
            if (firstEnding == TransactionEnding.Commit)
            {
                Assert.Multiple(() =>
                {
                    Assert.That(read.Execution!.JobId, Is.EqualTo(jobIdA));
                    Assert.That(read.Execution.Status, Is.EqualTo(JobExecutionStatus.Processing));
                    Assert.That(read.Execution.Attempt, Is.EqualTo(1));
                });
            }
            else
            {
                Assert.Multiple(() =>
                {
                    Assert.That(read.Execution!.JobId, Is.EqualTo(jobIdB));
                    Assert.That(read.Execution.Status, Is.EqualTo(JobExecutionStatus.Processing));
                    Assert.That(read.Execution.Attempt, Is.EqualTo(1));
                });
            }

            var rows = await database.ReadRowsAsync();
            Assert.That(rows, Has.Count.EqualTo(1));
            Assert.That(rows[0].JobId, Is.EqualTo(firstEnding == TransactionEnding.Commit ? jobIdA : jobIdB));
            Assert.That(rows[0].Status, Is.EqualTo(JobExecutionStatusLabels.Processing));
            Assert.That(rows[0].Attempt, Is.EqualTo(1));
        }
        finally
        {
            await heldA.DisposeAsync();
            if (pendingB is not null)
            {
                await pendingB.AwaitQuietlyAsync();
            }

            if (heldB is not null)
            {
                await heldB.DisposeAsync();
            }
        }
    }

    [Test]
    public async Task TryAcquireAsync_RP_60_DB_07_TakeOver_ShouldAdvanceAttemptAndKeepJobVersion()
    {
        var key = JobExecutionTestValues.TrashKey(JobExecutionTestValues.PublicId(1));
        var jobId = JobExecutionTestValues.PublicId(11);
        var seed = await SeedExpiredProcessingAsync(key, jobId, attempt: 2);
        var outboxBefore = await database!.CountOutboxRowsAsync();

        await using var scope = database.CreateScope();
        await using var observer = await database.OpenConnectionAsync();
        Captured<JobExecutionRead> readCall = null!;
        Captured<WorkerJobExecution?> acquireCall = null!;
        DateTimeOffset observedExpiry = default;
        DateTimeOffset before = default;
        DateTimeOffset after = default;
        var executed = await scope.Executor.ExecuteAsync(async ct =>
        {
            await scope.Context.Database.ExecuteSqlRawAsync("SELECT pg_sleep(0.2)", ct);
            before = await JobExecutionTestDatabase.GetDatabaseTimeAsync(observer, ct);
            readCall = await PortCall.CaptureAsync(
                token => scope.Executions.ReadAsync(key, token), ct);
            if (readCall.Result is not { IsSuccess: true, Value.Execution: not null })
            {
                return PortCall.Rollback();
            }

            var observed = readCall.Result.Value.Execution!;
            observedExpiry = observed.LeaseExpiresAt!.Value;
            var delivery = JobExecutionTestValues.TrashDelivery(
                key,
                sourceMessageId: JobExecutionTestValues.TrashNextMessageId,
                consumerName: "trash-w2",
                jobType: observed.Delivery.JobType,
                jobVersion: 3);
            var claim = JobExecutionTestValues.TakeOver(
                delivery, observed.JobId, observed.Attempt, observed.LeaseExpiresAt.Value,
                TimeSpan.FromSeconds(90));
            acquireCall = await PortCall.CaptureAsync(
                token => scope.Executions.TryAcquireAsync(claim, token), ct);
            after = await JobExecutionTestDatabase.GetDatabaseTimeAsync(observer, ct);
            return acquireCall.Result is { IsSuccess: true, Value: not null }
                ? PortCall.Commit()
                : PortCall.Rollback();
        }, IsolationLevel.ReadCommitted);
        Assert.That(executed.IsSuccess, Is.True, executed.ToString());

        var observedRead = readCall.Value();
        Assert.That(observedRead.Execution, Is.Not.Null);
        JobExecutionTestAssertions.AssertMatchesRow(observedRead.Execution!, seed.Row);
        Assert.That(observedExpiry, Is.EqualTo(seed.Row.LeaseExpiresAt));

        var acquired = acquireCall.Value();
        Assert.That(acquired, Is.Not.Null);
        var execution = acquired!;
        var t = execution.HeartbeatAt;
        Assert.Multiple(() =>
        {
            Assert.That(execution.Id, Is.EqualTo(seed.Row.Id));
            Assert.That(execution.JobId, Is.EqualTo(jobId));
            Assert.That(execution.Key, Is.EqualTo(key));
            Assert.That(execution.StartedAt, Is.EqualTo(seed.Row.StartedAt));
            Assert.That(execution.Delivery.JobType, Is.EqualTo(seed.Row.JobType));
            Assert.That(execution.Delivery.JobVersion, Is.EqualTo(2));
            Assert.That(execution.Delivery.JobVersion, Is.Not.EqualTo(3));
            Assert.That(execution.Delivery.SourceMessageId, Is.EqualTo(JobExecutionTestValues.TrashNextMessageId));
            Assert.That(execution.Delivery.ConsumerName, Is.EqualTo("trash-w2"));
            Assert.That(execution.Attempt, Is.EqualTo(3));
            Assert.That(execution.Status, Is.EqualTo(JobExecutionStatus.Processing));
            Assert.That(execution.LeaseExpiresAt, Is.EqualTo(t.AddSeconds(90)));
            Assert.That(execution.Lease, Is.EqualTo(new JobLease(jobId, 3, TimeSpan.FromSeconds(90))));
            Assert.That(execution.CompletedAt, Is.Null);
            Assert.That(execution.ResultJson, Is.Null);
            Assert.That(execution.FailureId, Is.Null);
            Assert.That(execution.LastErrorCode, Is.Null);
            Assert.That(execution.DlqMessageId, Is.Null);
        });
        JobExecutionTestAssertions.AssertTimestampInRange(t, before, after, "HeartbeatAt");

        var row = await database.FindRowAsync(key);
        Assert.That(row, Is.Not.Null);
        JobExecutionTestAssertions.AssertMatchesRow(execution, row!);
        var outboxAfter = await database.CountOutboxRowsAsync();
        Assert.Multiple(() =>
        {
            Assert.That(row!.JobVersion, Is.EqualTo(2));
            Assert.That(outboxAfter, Is.EqualTo(outboxBefore));
        });
    }

    [TestCase(TakeOverMismatch.LeaseActive)]
    [TestCase(TakeOverMismatch.AttemptAdvanced)]
    [TestCase(TakeOverMismatch.ExpiryDiffers)]
    [TestCase(TakeOverMismatch.Succeeded)]
    [TestCase(TakeOverMismatch.Failed)]
    [TestCase(TakeOverMismatch.Dead)]
    [TestCase(TakeOverMismatch.UnknownJobId)]
    [TestCase(TakeOverMismatch.OtherKeyJobId)]
    public async Task TryAcquireAsync_RP_60_DB_08_TakeOverMismatch_ShouldReturnNullWithoutChange(TakeOverMismatch mismatch)
    {
        var key = JobExecutionTestValues.TrashKey(JobExecutionTestValues.PublicId(1));
        var otherKey = JobExecutionTestValues.TrashKey(JobExecutionTestValues.PublicId(2));
        var jobId = JobExecutionTestValues.PublicId(11);
        var now = await database!.GetDatabaseTimeAsync();
        JobExecutionKey seededKey = key;
        Guid claimJobId = jobId;
        JobExecutionSeed seed;
        DateTimeOffset expectedExpiry;
        switch (mismatch)
        {
            case TakeOverMismatch.LeaseActive:
                seed = ProcessingSeed(key, jobId, now, expired: false, attempt: 2);
                expectedExpiry = seed.LeaseExpiresAt!.Value;
                break;
            case TakeOverMismatch.AttemptAdvanced:
                seed = ProcessingSeed(key, jobId, now, expired: true, attempt: 3);
                expectedExpiry = seed.LeaseExpiresAt!.Value;
                break;
            case TakeOverMismatch.ExpiryDiffers:
                seed = ProcessingSeed(key, jobId, now, expired: true, attempt: 2);
                expectedExpiry = seed.LeaseExpiresAt!.Value.AddSeconds(1);
                break;
            case TakeOverMismatch.Succeeded:
                seed = JobExecutionSeeds.Succeeded(key, jobId, JobExecutionTestValues.BaseTime,
                    JobExecutionTestValues.BaseTime.AddSeconds(5), JobExecutionTestValues.BaseTime.AddSeconds(10),
                    """{"ok":true}""", attempt: 2);
                expectedExpiry = now.AddSeconds(-1);
                break;
            case TakeOverMismatch.Failed:
                seed = JobExecutionSeeds.Failed(key, jobId, JobExecutionTestValues.PublicId(31),
                    JobExecutionTestValues.BaseTime, JobExecutionTestValues.BaseTime.AddSeconds(5),
                    JobExecutionTestValues.BaseTime.AddSeconds(10), attempt: 2);
                expectedExpiry = now.AddSeconds(-1);
                break;
            case TakeOverMismatch.Dead:
                seed = JobExecutionSeeds.Dead(key, jobId, JobExecutionTestValues.PublicId(31),
                    JobExecutionTestValues.LegacyDeadLetterId, JobExecutionTestValues.BaseTime,
                    JobExecutionTestValues.BaseTime.AddSeconds(5), JobExecutionTestValues.BaseTime.AddSeconds(10),
                    attempt: 2);
                expectedExpiry = now.AddSeconds(-1);
                break;
            case TakeOverMismatch.UnknownJobId:
                seed = ProcessingSeed(key, jobId, now, expired: true, attempt: 2);
                claimJobId = JobExecutionTestValues.PublicId(12);
                expectedExpiry = seed.LeaseExpiresAt!.Value;
                break;
            case TakeOverMismatch.OtherKeyJobId:
                seededKey = otherKey;
                seed = ProcessingSeed(otherKey, jobId, now, expired: true, attempt: 2);
                expectedExpiry = seed.LeaseExpiresAt!.Value;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(mismatch), mismatch, null);
        }

        var before = await database.SeedAsync(seed);
        var claim = JobExecutionTestValues.TakeOver(
            JobExecutionTestValues.TrashDelivery(key), claimJobId, 2, expectedExpiry);

        await using var scope = database.CreateScope();
        Captured<WorkerJobExecution?> acquireCall = null!;
        Captured<JobExecutionRead> readCall = null!;
        var executed = await scope.Executor.ExecuteAsync(async ct =>
        {
            acquireCall = await PortCall.CaptureAsync(
                token => scope.Executions.TryAcquireAsync(claim, token), ct);
            readCall = await PortCall.CaptureAsync(
                token => scope.Executions.ReadAsync(key, token), ct);
            return acquireCall.Result is { IsSuccess: true } && readCall.Result is { IsSuccess: true }
                ? PortCall.Commit()
                : PortCall.Rollback();
        }, IsolationLevel.ReadCommitted);
        Assert.That(executed.IsSuccess, Is.True, executed.ToString());
        Assert.That(acquireCall.Value(), Is.Null);

        var read = readCall.Value();
        if (mismatch == TakeOverMismatch.OtherKeyJobId)
        {
            Assert.That(read.Execution, Is.Null);
            Assert.That(await database.CountRowsForKeyAsync(key), Is.Zero);
        }
        else
        {
            Assert.That(read.Execution, Is.Not.Null);
            JobExecutionTestAssertions.AssertMatchesRow(read.Execution!, before);
        }

        var row = await database.FindRowAsync(seededKey);
        Assert.That(row, Is.Not.Null);
        JobExecutionTestAssertions.AssertRowsEqual(before, row!);
    }

    [Test]
    public async Task TryAcquireAsync_RP_60_DB_09_StaleObservation_ShouldReturnNullAndRereadCommittedTakeOver()
    {
        var key = JobExecutionTestValues.TrashKey(JobExecutionTestValues.PublicId(1));
        var jobId = JobExecutionTestValues.PublicId(11);
        var seeded = await SeedExpiredProcessingAsync(key, jobId, attempt: 1, consumerName: JobExecutionTestValues.TrashConsumer);
        var observedExpiry = seeded.Row.LeaseExpiresAt!.Value;

        await using var scopeA = database!.CreateScope();
        await using var scopeB = database.CreateScope();
        var heldA = await JobExecutionTestLocking.BeginTransactionAsync(scopeA);
        try
        {
            var firstCall = await PortCall.CaptureAsync(ct => scopeA.Executions.ReadAsync(key, ct));
            var firstSnapshot = firstCall.Value().Execution;
            Assert.That(firstSnapshot, Is.Not.Null);
            JobExecutionTestAssertions.AssertMatchesRow(firstSnapshot!, seeded.Row);
            Assert.Multiple(() =>
            {
                Assert.That(firstSnapshot!.Attempt, Is.EqualTo(1));
                Assert.That(firstSnapshot.Delivery.ConsumerName, Is.EqualTo(JobExecutionTestValues.TrashConsumer));
            });

            var bClaim = JobExecutionTestValues.TakeOver(
                JobExecutionTestValues.TrashDelivery(key, consumerName: "trash-w2"),
                jobId, 1, observedExpiry);
            var bCall = await PortCall.InTransactionAsync(
                scopeB, ct => scopeB.Executions.TryAcquireAsync(bClaim, ct));
            var bExecution = bCall.Value();
            Assert.That(bExecution, Is.Not.Null);
            Assert.Multiple(() =>
            {
                Assert.That(bExecution!.Attempt, Is.EqualTo(2));
                Assert.That(bExecution.Delivery.ConsumerName, Is.EqualTo("trash-w2"));
                Assert.That(bExecution.LeaseExpiresAt, Is.GreaterThan(observedExpiry));
            });

            var aClaim = JobExecutionTestValues.TakeOver(
                JobExecutionTestValues.TrashDelivery(key, consumerName: "trash-w3"),
                jobId, 1, observedExpiry);
            var aTakeOverCall = await PortCall.CaptureAsync(
                ct => scopeA.Executions.TryAcquireAsync(aClaim, ct));
            Assert.That(aTakeOverCall.Value(), Is.Null);

            var secondCall = await PortCall.CaptureAsync(ct => scopeA.Executions.ReadAsync(key, ct));
            var secondSnapshot = secondCall.Value().Execution;
            Assert.That(secondSnapshot, Is.Not.Null);
            JobExecutionTestAssertions.AssertEquivalentExecution(bExecution!, secondSnapshot!);
            await heldA.CommitAsync();

            Assert.Multiple(() =>
            {
                Assert.That(secondSnapshot, Is.Not.SameAs(firstSnapshot));
                Assert.That(firstSnapshot.Attempt, Is.EqualTo(1));
                Assert.That(firstSnapshot.Delivery.ConsumerName, Is.EqualTo(JobExecutionTestValues.TrashConsumer));
                Assert.That(firstSnapshot.LeaseExpiresAt, Is.EqualTo(observedExpiry));
            });
            var row = await database.FindRowAsync(key);
            Assert.That(row, Is.Not.Null);
            JobExecutionTestAssertions.AssertMatchesRow(bExecution!, row!);
        }
        finally
        {
            await heldA.DisposeAsync();
        }
    }

    [TestCase(TransactionEnding.Commit)]
    [TestCase(TransactionEnding.Rollback)]
    public async Task TryAcquireAsync_RP_60_DB_10_ConcurrentTakeOver_ShouldLetOneAttemptWin(TransactionEnding firstEnding)
    {
        var key = JobExecutionTestValues.TrashKey(JobExecutionTestValues.PublicId(1));
        var jobId = JobExecutionTestValues.PublicId(11);
        var seeded = await SeedExpiredProcessingAsync(key, jobId, attempt: 2, consumerName: JobExecutionTestValues.TrashConsumer);
        var observedExpiry = seeded.Row.LeaseExpiresAt!.Value;
        var claimA = JobExecutionTestValues.TakeOver(
            JobExecutionTestValues.TrashDelivery(key, consumerName: "trash-w1"), jobId, 2, observedExpiry);
        var claimB = JobExecutionTestValues.TakeOver(
            JobExecutionTestValues.TrashDelivery(key, consumerName: "trash-w2",
                sourceMessageId: JobExecutionTestValues.TrashNextMessageId), jobId, 2, observedExpiry);

        await using var scopeA = database!.CreateScope();
        await using var scopeB = database.CreateScope();
        await using var observer = await database.OpenConnectionAsync();
        var heldA = await JobExecutionTestLocking.BeginTransactionAsync(scopeA);
        HeldJobTransaction? heldB = null;
        PendingCall<WorkerJobExecution?>? pendingB = null;
        try
        {
            var aCall = await PortCall.CaptureAsync(ct => scopeA.Executions.TryAcquireAsync(claimA, ct));
            var aExecution = aCall.Value();
            Assert.That(aExecution, Is.Not.Null);
            Assert.Multiple(() =>
            {
                Assert.That(aExecution!.Attempt, Is.EqualTo(3));
                Assert.That(aExecution.Delivery.ConsumerName, Is.EqualTo("trash-w1"));
            });

            heldB = await JobExecutionTestLocking.BeginTransactionAsync(scopeB);
            pendingB = JobExecutionTestLocking.StartCall(
                heldB.BackendPid, ct => scopeB.Executions.TryAcquireAsync(claimB, ct));
            await JobExecutionTestLocking.WaitUntilBlockedByAsync(observer, pendingB, heldA.BackendPid);

            await heldA.EndAsync(firstEnding);
            var bCall = await pendingB.Task.WaitAsync(JobExecutionTestDatabase.Timeout);
            var bExecution = bCall.Value();
            await heldB.CommitAsync();

            var row = await database.FindRowAsync(key);
            Assert.That(row, Is.Not.Null);
            if (firstEnding == TransactionEnding.Commit)
            {
                Assert.That(bExecution, Is.Null);
                JobExecutionTestAssertions.AssertMatchesRow(aExecution!, row!);
                Assert.Multiple(() =>
                {
                    Assert.That(row!.Attempt, Is.EqualTo(3));
                    Assert.That(row.ConsumerName, Is.EqualTo("trash-w1"));
                });
            }
            else
            {
                Assert.That(bExecution, Is.Not.Null);
                JobExecutionTestAssertions.AssertMatchesRow(bExecution!, row!);
                Assert.Multiple(() =>
                {
                    Assert.That(row!.Attempt, Is.EqualTo(3));
                    Assert.That(row.ConsumerName, Is.EqualTo("trash-w2"));
                });
            }
        }
        finally
        {
            await heldA.DisposeAsync();
            if (pendingB is not null)
            {
                await pendingB.AwaitQuietlyAsync();
            }

            if (heldB is not null)
            {
                await heldB.DisposeAsync();
            }
        }
    }

    [TestCase(AcquireFailure.StartCanceled)]
    [TestCase(AcquireFailure.StartSessionTerminated)]
    [TestCase(AcquireFailure.TakeOverCanceled)]
    [TestCase(AcquireFailure.TakeOverSessionTerminated)]
    [TestCase(AcquireFailure.JobIdConflict)]
    public async Task TryAcquireAsync_RP_60_DB_11_Failure_ShouldPropagateInsteadOfNull(AcquireFailure failure)
    {
        var key = JobExecutionTestValues.TrashKey(JobExecutionTestValues.PublicId(1));
        if (failure == AcquireFailure.JobIdConflict)
        {
            await VerifyJobIdConflictAsync(failure);
            return;
        }

        if (failure is AcquireFailure.StartCanceled or AcquireFailure.StartSessionTerminated)
        {
            await VerifyStartInterruptionAsync(failure);
            return;
        }

        await VerifyTakeOverInterruptionAsync(failure);
    }

    [TestCase(ClaimKind.Start)]
    [TestCase(ClaimKind.TakeOver)]
    public async Task TryAcquireAsync_RP_60_DB_12_SubMicrosecondDuration_ShouldThrowArgumentException(ClaimKind claim)
    {
        var key = JobExecutionTestValues.TrashKey(JobExecutionTestValues.PublicId(1));
        var jobId = JobExecutionTestValues.PublicId(11);
        var duration = TimeSpan.FromSeconds(60) + TimeSpan.FromTicks(1);
        JobExecutionRow? before = null;
        if (claim == ClaimKind.TakeOver)
        {
            var seeded = await SeedExpiredProcessingAsync(key, jobId, attempt: 2);
            before = seeded.Row;
        }
        var delivery = JobExecutionTestValues.TrashDelivery(
            key,
            sourceMessageId: claim == ClaimKind.TakeOver
                ? JobExecutionTestValues.TrashNextMessageId
                : JobExecutionTestValues.TrashMessageId,
            consumerName: claim == ClaimKind.TakeOver ? "trash-w2" : JobExecutionTestValues.TrashConsumer);
        JobClaim jobClaim = claim == ClaimKind.Start
            ? JobExecutionTestValues.Start(delivery, jobId, duration)
            : JobExecutionTestValues.TakeOver(delivery, jobId, 2, before!.LeaseExpiresAt!.Value, duration);

        await using var scope = database!.CreateScope();
        using var recorder = new NpgsqlCommandRecorder();
        Captured<WorkerJobExecution?> acquireCall = null!;
        Captured<JobExecutionRead> readCall = null!;
        int commandCount = -1;
        var executed = await scope.Executor.ExecuteAsync(async ct =>
        {
            recorder.Clear();
            acquireCall = await PortCall.CaptureAsync(
                token => scope.Executions.TryAcquireAsync(jobClaim, token), ct);
            commandCount = recorder.CommandCount;
            readCall = await PortCall.CaptureAsync(
                token => scope.Executions.ReadAsync(key, token), ct);
            return readCall.Result is { IsSuccess: true } ? PortCall.Commit() : PortCall.Rollback();
        }, IsolationLevel.ReadCommitted);
        Assert.That(executed.IsSuccess, Is.True, executed.ToString());
        acquireCall.RequireException<ArgumentException>();
        Assert.That(commandCount, Is.Zero, "Sub-microsecond duration must be rejected before SQL.");
        var read = readCall.Value();
        if (claim == ClaimKind.Start)
        {
            Assert.That(read.Execution, Is.Null);
            Assert.That(await database.CountRowsForKeyAsync(key), Is.Zero);
        }
        else
        {
            Assert.That(read.Execution, Is.Not.Null);
            JobExecutionTestAssertions.AssertMatchesRow(read.Execution!, before!);
            var after = await database.FindRowAsync(key);
            JobExecutionTestAssertions.AssertRowsEqual(before!, after!);
        }
    }

    [TestCase(ClaimKind.Start)]
    [TestCase(ClaimKind.TakeOver)]
    public async Task TryAcquireAsync_RP_60_DB_12_MicrosecondDuration_ShouldStoreExactLease(ClaimKind claim)
    {
        var key = JobExecutionTestValues.TrashKey(JobExecutionTestValues.PublicId(1));
        var jobId = JobExecutionTestValues.PublicId(11);
        var duration = TimeSpan.FromSeconds(60) + TimeSpan.FromTicks(10);
        JobExecutionRow? before = null;
        if (claim == ClaimKind.TakeOver)
        {
            var seeded = await SeedExpiredProcessingAsync(key, jobId, attempt: 2);
            before = seeded.Row;
        }

        var delivery = JobExecutionTestValues.TrashDelivery(
            key,
            sourceMessageId: claim == ClaimKind.TakeOver
                ? JobExecutionTestValues.TrashNextMessageId
                : JobExecutionTestValues.TrashMessageId,
            consumerName: claim == ClaimKind.TakeOver ? "trash-w2" : JobExecutionTestValues.TrashConsumer);
        JobClaim jobClaim = claim == ClaimKind.Start
            ? JobExecutionTestValues.Start(delivery, jobId, duration)
            : JobExecutionTestValues.TakeOver(delivery, jobId, 2, before!.LeaseExpiresAt!.Value, duration);

        await using var scope = database!.CreateScope();
        Captured<WorkerJobExecution?> acquireCall = null!;
        var executed = await scope.Executor.ExecuteAsync(async ct =>
        {
            acquireCall = await PortCall.CaptureAsync(
                token => scope.Executions.TryAcquireAsync(jobClaim, token), ct);
            return acquireCall.Result is { IsSuccess: true, Value: not null }
                ? PortCall.Commit()
                : PortCall.Rollback();
        }, IsolationLevel.ReadCommitted);
        Assert.That(executed.IsSuccess, Is.True, executed.ToString());

        var execution = acquireCall.Value();
        Assert.That(execution, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(execution!.Lease!.Value.Duration, Is.EqualTo(duration));
            Assert.That(execution.LeaseExpiresAt - execution.HeartbeatAt, Is.EqualTo(duration));
            Assert.That(execution.Status, Is.EqualTo(JobExecutionStatus.Processing));
            Assert.That(execution.Attempt, Is.EqualTo(claim == ClaimKind.Start ? 1 : 3));
        });
        var row = await database.FindRowAsync(key);
        Assert.That(row, Is.Not.Null);
        Assert.That(row!.LeaseExpiresAt!.Value - row.HeartbeatAt, Is.EqualTo(duration));
        JobExecutionTestAssertions.AssertMatchesRow(execution, row);
    }

    private static JobExecutionSeed ProcessingSeed(
        JobExecutionKey key,
        Guid jobId,
        DateTimeOffset now,
        bool expired,
        int attempt,
        string consumerName = JobExecutionTestValues.TrashConsumer)
    {
        var leaseExpiresAt = expired ? now.AddSeconds(-1) : now.AddSeconds(30);
        var heartbeatAt = leaseExpiresAt.AddSeconds(-60);
        var startedAt = heartbeatAt.AddSeconds(-10);
        return JobExecutionSeeds.Processing(
            key, jobId, startedAt, heartbeatAt, leaseExpiresAt, attempt, consumerName);
    }

    private async Task<JobExecutionRow> SeedExistingExecutionAsync(
        JobExecutionKey key, Guid jobId, ExistingExecution existing)
    {
        var started = JobExecutionTestValues.BaseTime;
        var seed = existing switch
        {
            ExistingExecution.ActiveProcessing => ProcessingSeed(
                key, jobId, await database!.GetDatabaseTimeAsync(), expired: false, attempt: 2),
            ExistingExecution.ExpiredProcessing => ProcessingSeed(
                key, jobId, await database!.GetDatabaseTimeAsync(), expired: true, attempt: 2),
            ExistingExecution.Succeeded => JobExecutionSeeds.Succeeded(
                key, jobId, started, started.AddSeconds(5), started.AddSeconds(10), """{"ok":true}"""),
            ExistingExecution.Failed => JobExecutionSeeds.Failed(
                key, jobId, JobExecutionTestValues.PublicId(31), started, started.AddSeconds(5),
                started.AddSeconds(10)),
            ExistingExecution.Dead => JobExecutionSeeds.Dead(
                key, jobId, JobExecutionTestValues.PublicId(31), JobExecutionTestValues.LegacyDeadLetterId,
                started, started.AddSeconds(5), started.AddSeconds(10)),
            _ => throw new ArgumentOutOfRangeException(nameof(existing), existing, null),
        };
        return await database!.SeedAsync(seed);
    }

    private async Task<(JobExecutionSeed Seed, JobExecutionRow Row)> SeedExpiredProcessingAsync(
        JobExecutionKey key,
        Guid jobId,
        int attempt,
        string? consumerName = null)
    {
        var now = await database!.GetDatabaseTimeAsync();
        var leaseExpiresAt = now.AddSeconds(-1);
        var heartbeatAt = leaseExpiresAt.AddSeconds(-60);
        var startedAt = heartbeatAt.AddSeconds(-10);
        var seed = JobExecutionSeeds.Processing(
            key, jobId, startedAt, heartbeatAt, leaseExpiresAt, attempt,
            consumerName ?? JobExecutionTestValues.TrashConsumer);
        var row = await database.SeedAsync(seed);
        return (seed, row);
    }

    private async Task VerifyStartInterruptionAsync(AcquireFailure failure)
    {
        var key = JobExecutionTestValues.TrashKey(JobExecutionTestValues.PublicId(1));
        var jobId = JobExecutionTestValues.PublicId(11);
        var started = JobExecutionTestValues.BaseTime;
        var seed = JobExecutionSeeds.Succeeded(
            key, jobId, started, started.AddSeconds(5), started.AddSeconds(10), """{"ok":true}""");
        var claim = JobExecutionTestValues.Start(
            JobExecutionTestValues.TrashDelivery(key), JobExecutionTestValues.PublicId(12));

        await using var observer = await database!.OpenConnectionAsync();
        await using var probe = await database.OpenConnectionAsync();
        await using var scopeB = database.CreateScope();
        var observerTransaction = await observer.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        HeldJobTransaction? heldB = null;
        PendingCall<WorkerJobExecution?>? pendingB = null;
        using var cancellation = new CancellationTokenSource();
        try
        {
            var seedId = await JobExecutionTestDatabase.InsertRowAsync(observer, seed, observerTransaction);
            var observerPid = await observer.QuerySingleAsync<int>(new CommandDefinition(
                "SELECT pg_backend_pid()", transaction: observerTransaction));
            heldB = await JobExecutionTestLocking.BeginTransactionAsync(scopeB);
            pendingB = JobExecutionTestLocking.StartCall(
                heldB.BackendPid, ct => scopeB.Executions.TryAcquireAsync(claim, ct), cancellation.Token);
            await JobExecutionTestLocking.WaitUntilBlockedByAsync(probe, pendingB, observerPid);

            if (failure == AcquireFailure.StartCanceled)
            {
                await cancellation.CancelAsync();
                var interrupted = await pendingB.Task.WaitAsync(JobExecutionTestDatabase.Timeout);
                interrupted.RequireException<OperationCanceledException>(exact: false);
            }
            else
            {
                await JobExecutionTestLocking.TerminateSessionAsync(probe, heldB.BackendPid);
                var interrupted = await pendingB.Task.WaitAsync(JobExecutionTestDatabase.Timeout);
                interrupted.RequireErrorCode(ErrorCodes.Common.DependencyUnavailable);
            }

            await heldB.RollbackAsync();
            await observerTransaction.CommitAsync();
            var rows = await database.ReadRowsAsync();
            Assert.Multiple(() =>
            {
                Assert.That(rows, Has.Count.EqualTo(1));
                Assert.That(rows[0].JobId, Is.EqualTo(jobId));
            });
            JobExecutionTestAssertions.AssertRowsEqual(seed.ToRow(seedId), rows[0]);
            Assert.That(await database!.CountRowsForJobIdAsync(JobExecutionTestValues.PublicId(12)), Is.Zero);
        }
        finally
        {
            await cancellation.CancelAsync();
            await observerTransaction.DisposeAsync();
            if (pendingB is not null)
            {
                await pendingB.AwaitQuietlyAsync();
            }

            if (heldB is not null)
            {
                await heldB.DisposeAsync();
            }
        }
    }

    private async Task VerifyTakeOverInterruptionAsync(AcquireFailure failure)
    {
        var key = JobExecutionTestValues.TrashKey(JobExecutionTestValues.PublicId(1));
        var jobId = JobExecutionTestValues.PublicId(11);
        var seeded = await SeedExpiredProcessingAsync(key, jobId, attempt: 2);
        var observedExpiry = seeded.Row.LeaseExpiresAt!.Value;
        var claim = JobExecutionTestValues.TakeOver(
            JobExecutionTestValues.TrashDelivery(
                key, sourceMessageId: JobExecutionTestValues.TrashNextMessageId, consumerName: "trash-w2"),
            jobId, 2, observedExpiry);

        await using var probe = await database!.OpenConnectionAsync();
        await using var scopeB = database.CreateScope();
        var rowLock = await JobExecutionTestLocking.HoldRowLockAsync(database!, jobId);
        HeldJobTransaction? heldB = null;
        PendingCall<WorkerJobExecution?>? pendingB = null;
        using var cancellation = new CancellationTokenSource();
        try
        {
            heldB = await JobExecutionTestLocking.BeginTransactionAsync(scopeB);
            pendingB = JobExecutionTestLocking.StartCall(
                heldB.BackendPid, ct => scopeB.Executions.TryAcquireAsync(claim, ct), cancellation.Token);
            await JobExecutionTestLocking.WaitUntilBlockedByAsync(probe, pendingB, rowLock.BackendPid);

            if (failure == AcquireFailure.TakeOverCanceled)
            {
                await cancellation.CancelAsync();
                var interrupted = await pendingB.Task.WaitAsync(JobExecutionTestDatabase.Timeout);
                interrupted.RequireException<OperationCanceledException>(exact: false);
            }
            else
            {
                await JobExecutionTestLocking.TerminateSessionAsync(probe, heldB.BackendPid);
                var interrupted = await pendingB.Task.WaitAsync(JobExecutionTestDatabase.Timeout);
                interrupted.RequireErrorCode(ErrorCodes.Common.DependencyUnavailable);
            }

            await heldB.RollbackAsync();
            await rowLock.RollbackAsync();
            var row = await database.FindRowAsync(key);
            Assert.That(row, Is.Not.Null);
            JobExecutionTestAssertions.AssertRowsEqual(seeded.Row, row!);
        }
        finally
        {
            await cancellation.CancelAsync();
            await rowLock.DisposeAsync();
            if (pendingB is not null)
            {
                await pendingB.AwaitQuietlyAsync();
            }

            if (heldB is not null)
            {
                await heldB.DisposeAsync();
            }
        }
    }

    private async Task VerifyJobIdConflictAsync(AcquireFailure failure)
    {
        var key = JobExecutionTestValues.TrashKey(JobExecutionTestValues.PublicId(1));
        var otherKey = JobExecutionTestValues.TrashKey(JobExecutionTestValues.PublicId(2));
        var jobId = JobExecutionTestValues.PublicId(11);
        var started = JobExecutionTestValues.BaseTime;
        var seed = JobExecutionSeeds.Succeeded(
            otherKey, jobId, started, started.AddSeconds(5), started.AddSeconds(10), """{"ok":true}""");
        var before = await database!.SeedAsync(seed);
        var claim = JobExecutionTestValues.Start(JobExecutionTestValues.TrashDelivery(key), jobId);

        await using var scope = database.CreateScope();
        Captured<WorkerJobExecution?> call = null!;
        var executed = await scope.Executor.ExecuteAsync(async ct =>
        {
            call = await PortCall.CaptureAsync(
                token => scope.Executions.TryAcquireAsync(claim, token), ct);
            return PortCall.Rollback();
        }, IsolationLevel.ReadCommitted);
        Assert.That(executed.IsFailed, Is.True);
        var postgres = call.RequirePostgresError(PostgresErrorCodes.UniqueViolation);
        Assert.That(postgres.ConstraintName, Does.Contain("job_id").IgnoreCase);

        Assert.That(await database!.CountRowsForKeyAsync(key), Is.Zero);
        var rows = await database.ReadRowsAsync();
        Assert.That(rows, Has.Count.EqualTo(1));
        JobExecutionTestAssertions.AssertRowsEqual(before, rows[0]);
    }
}
