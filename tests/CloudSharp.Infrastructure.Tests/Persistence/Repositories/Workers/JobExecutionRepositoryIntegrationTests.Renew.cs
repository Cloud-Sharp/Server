using System.Data;
using CloudSharp.Core.Abstractions.Persistence.Workers;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Workers;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Workers;

// RP-61 TryRenewAsync: SQL 문 실행 시각 기준의 갱신, 점유 상실의 false, 인계와의 경합, 점유 기간 정밀도.
public sealed partial class JobExecutionRepositoryIntegrationTests
{
    [Test]
    public async Task TryRenewAsync_RP_61_DB_01_WithoutActiveTransaction_ShouldThrowWithoutChange()
    {
        var key = JobExecutionTestValues.TrashKey(JobExecutionTestValues.PublicId(1));
        var jobId = JobExecutionTestValues.PublicId(11);
        var now = await database!.GetDatabaseTimeAsync();
        var row = await database.SeedAsync(ProcessingSeed(key, jobId, now, expired: false, attempt: 2));

        await using var scope = database.CreateScope();
        var call = await PortCall.CaptureAsync(
            ct => scope.Executions.TryRenewAsync(new JobLease(jobId, 2, TimeSpan.FromSeconds(60)), ct));

        call.RequireException<InvalidOperationException>();
        var after = await database.FindRowAsync(key);
        JobExecutionTestAssertions.AssertRowsEqual(row, after!);
    }

    [TestCase(TransactionEnding.Commit)]
    [TestCase(TransactionEnding.Rollback)]
    public async Task TryRenewAsync_RP_61_DB_02_ActiveLease_ShouldExtendFromStatementTime(TransactionEnding ending)
    {
        var key = JobExecutionTestValues.TrashKey(JobExecutionTestValues.PublicId(1));
        var jobId = JobExecutionTestValues.PublicId(11);
        var now = await database!.GetDatabaseTimeAsync();
        var seed = ProcessingSeed(key, jobId, now, expired: false, attempt: 2, consumerName: "trash-w2");
        var before = await database.SeedAsync(seed);

        await using var scope = database.CreateScope();
        await using var observer = await database.OpenConnectionAsync();
        Captured<bool> renewCall = null!;
        JobExecutionRow? observerBeforeCommit = null;
        DateTimeOffset beforeTime = default;
        DateTimeOffset afterTime = default;
        var executed = await scope.Executor.ExecuteAsync(async ct =>
        {
            await scope.Context.Database.ExecuteSqlRawAsync("SELECT pg_sleep(0.2)", ct);
            beforeTime = await JobExecutionTestDatabase.GetDatabaseTimeAsync(observer, ct);
            renewCall = await PortCall.CaptureAsync(
                token => scope.Executions.TryRenewAsync(
                    new JobLease(jobId, 2, TimeSpan.FromSeconds(60)), token), ct);
            afterTime = await JobExecutionTestDatabase.GetDatabaseTimeAsync(observer, ct);
            observerBeforeCommit = await JobExecutionTestDatabase.FindRowAsync(
                observer, key, cancellationToken: ct);
            if (ending == TransactionEnding.Rollback)
            {
                return PortCall.Rollback();
            }

            return renewCall.Result is { IsSuccess: true } ? PortCall.Commit() : PortCall.Rollback();
        }, IsolationLevel.ReadCommitted);
        Assert.That(executed.IsSuccess, Is.EqualTo(ending == TransactionEnding.Commit), executed.ToString());
        Assert.That(renewCall.Value(), Is.True);
        Assert.That(observerBeforeCommit, Is.Not.Null);
        JobExecutionTestAssertions.AssertRowsEqual(before, observerBeforeCommit!);

        var row = await database.FindRowAsync(key);
        Assert.That(row, Is.Not.Null);
        if (ending == TransactionEnding.Rollback)
        {
            JobExecutionTestAssertions.AssertRowsEqual(before, row!);
            return;
        }

        var t = row!.HeartbeatAt;
        JobExecutionTestAssertions.AssertTimestampInRange(t, beforeTime, afterTime, "HeartbeatAt");
        Assert.That(row.LeaseExpiresAt, Is.EqualTo(t.AddSeconds(60)));
        var expected = before with { HeartbeatAt = row.HeartbeatAt, LeaseExpiresAt = row.LeaseExpiresAt };
        JobExecutionTestAssertions.AssertRowsEqual(expected, row);

        await using var readerScope = database.CreateScope();
        var readCall = await PortCall.CaptureAsync(ct => readerScope.Executions.ReadAsync(key, ct));
        var read = readCall.Value();
        Assert.That(read.Execution, Is.Not.Null);
        JobExecutionTestAssertions.AssertMatchesRow(read.Execution!, row);
        Assert.That(read.Execution!.Lease, Is.EqualTo(new JobLease(jobId, 2, TimeSpan.FromSeconds(60))));
    }

    [TestCase(LostLease.ExpiredByMillisecond)]
    [TestCase(LostLease.TakenOver)]
    [TestCase(LostLease.Succeeded)]
    [TestCase(LostLease.Failed)]
    [TestCase(LostLease.Dead)]
    [TestCase(LostLease.UnknownJobId)]
    public async Task TryRenewAsync_RP_61_DB_03_LostLease_ShouldReturnFalseWithoutChange(LostLease lostLease)
    {
        var key = JobExecutionTestValues.TrashKey(JobExecutionTestValues.PublicId(1));
        var jobId = JobExecutionTestValues.PublicId(11);
        var seeded = await SeedLostLeaseAsync(key, jobId, lostLease);

        await using var scope = database!.CreateScope();
        Captured<bool> renewCall = null!;
        var executed = await scope.Executor.ExecuteAsync(async ct =>
        {
            renewCall = await PortCall.CaptureAsync(
                token => scope.Executions.TryRenewAsync(
                    new JobLease(seeded.CallJobId, 2, TimeSpan.FromSeconds(60)), token), ct);
            return renewCall.Result is { IsSuccess: true } ? PortCall.Commit() : PortCall.Rollback();
        }, IsolationLevel.ReadCommitted);
        Assert.That(executed.IsSuccess, Is.True, executed.ToString());
        Assert.That(renewCall.Value(), Is.False);
        var after = await database.FindRowAsync(key);
        JobExecutionTestAssertions.AssertRowsEqual(seeded.Row, after!);
    }

    [TestCase(TransactionEnding.Commit)]
    [TestCase(TransactionEnding.Rollback)]
    public async Task TryRenewAsync_RP_61_DB_04_RenewThenTakeOver_ShouldKeepOneOwner(TransactionEnding renewEnding)
    {
        var key = JobExecutionTestValues.TrashKey(JobExecutionTestValues.PublicId(1));
        var jobId = JobExecutionTestValues.PublicId(11);
        await using var observer = await database!.OpenConnectionAsync();
        var now = await JobExecutionTestDatabase.GetDatabaseTimeAsync(observer);
        var expiry = now.AddSeconds(2);
        var seed = JobExecutionSeeds.Processing(
            key, jobId, expiry.AddSeconds(-70), expiry.AddSeconds(-60), expiry, attempt: 2);
        var seedRow = await database.SeedAsync(seed);

        await using var scopeA = database.CreateScope();
        await using var scopeB = database.CreateScope();
        var heldA = await JobExecutionTestLocking.BeginTransactionAsync(scopeA);
        HeldJobTransaction? heldB = null;
        PendingCall<WorkerJobExecution?>? pendingB = null;
        try
        {
            var renewCall = await PortCall.CaptureAsync(
                ct => scopeA.Executions.TryRenewAsync(
                    new JobLease(jobId, 2, TimeSpan.FromSeconds(60)), ct));
            Assert.That(renewCall.Value(), Is.True);

            await JobExecutionTestLocking.WaitUntilDatabaseTimeAfterAsync(observer, expiry);

            heldB = await JobExecutionTestLocking.BeginTransactionAsync(scopeB);
            var claim = JobExecutionTestValues.TakeOver(
                JobExecutionTestValues.TrashDelivery(
                    key, sourceMessageId: JobExecutionTestValues.TrashNextMessageId, consumerName: "trash-w2"),
                jobId, 2, expiry);
            pendingB = JobExecutionTestLocking.StartCall(
                heldB.BackendPid, ct => scopeB.Executions.TryAcquireAsync(claim, ct));
            await JobExecutionTestLocking.WaitUntilBlockedByAsync(observer, pendingB, heldA.BackendPid);

            await heldA.EndAsync(renewEnding);
            var bCall = await pendingB.Task.WaitAsync(JobExecutionTestDatabase.Timeout);
            var bExecution = bCall.Value();
            await heldB.CommitAsync();

            var row = await database.FindRowAsync(key);
            Assert.That(row, Is.Not.Null);
            if (renewEnding == TransactionEnding.Commit)
            {
                Assert.That(bExecution, Is.Null);
                Assert.Multiple(() =>
                {
                    Assert.That(row!.Attempt, Is.EqualTo(2));
                    Assert.That(row.ConsumerName, Is.EqualTo(JobExecutionTestValues.TrashConsumer));
                    Assert.That(row.Status, Is.EqualTo(JobExecutionStatusLabels.Processing));
                    Assert.That(row.LeaseExpiresAt, Is.GreaterThan(expiry));
                    Assert.That(row.HeartbeatAt, Is.Not.EqualTo(seedRow.HeartbeatAt));
                    Assert.That(row.LeaseExpiresAt!.Value - row.HeartbeatAt, Is.EqualTo(TimeSpan.FromSeconds(60)));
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
                    Assert.That(row.Status, Is.EqualTo(JobExecutionStatusLabels.Processing));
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

    [TestCase(CallInterruption.Cancel)]
    [TestCase(CallInterruption.TerminateSession)]
    public async Task TryRenewAsync_RP_61_DB_05_InterruptedWhileBlocked_ShouldNotReturnFalse(CallInterruption interruption)
    {
        var key = JobExecutionTestValues.TrashKey(JobExecutionTestValues.PublicId(1));
        var jobId = JobExecutionTestValues.PublicId(11);
        var now = await database!.GetDatabaseTimeAsync();
        var before = await database.SeedAsync(ProcessingSeed(key, jobId, now, expired: false, attempt: 2));

        await using var observer = await database.OpenConnectionAsync();
        await using var scope = database.CreateScope();
        var rowLock = await JobExecutionTestLocking.HoldRowLockAsync(database, jobId);
        HeldJobTransaction? held = null;
        PendingCall<bool>? pending = null;
        using var cancellation = new CancellationTokenSource();
        try
        {
            held = await JobExecutionTestLocking.BeginTransactionAsync(scope);
            pending = JobExecutionTestLocking.StartCall(
                held.BackendPid,
                ct => scope.Executions.TryRenewAsync(new JobLease(jobId, 2, TimeSpan.FromSeconds(60)), ct),
                cancellation.Token);
            await JobExecutionTestLocking.WaitUntilBlockedByAsync(observer, pending, rowLock.BackendPid);

            if (interruption == CallInterruption.Cancel)
            {
                await cancellation.CancelAsync();
                var interrupted = await pending.Task.WaitAsync(JobExecutionTestDatabase.Timeout);
                interrupted.RequireException<OperationCanceledException>(exact: false);
            }
            else
            {
                await JobExecutionTestLocking.TerminateSessionAsync(observer, held.BackendPid);
                var interrupted = await pending.Task.WaitAsync(JobExecutionTestDatabase.Timeout);
                interrupted.RequireErrorCode(ErrorCodes.Common.DependencyUnavailable);
            }

            await held.RollbackAsync();
            await rowLock.RollbackAsync();
            var after = await database.FindRowAsync(key);
            JobExecutionTestAssertions.AssertRowsEqual(before, after!);
        }
        finally
        {
            await cancellation.CancelAsync();
            await rowLock.DisposeAsync();
            if (pending is not null)
            {
                await pending.AwaitQuietlyAsync();
            }

            if (held is not null)
            {
                await held.DisposeAsync();
            }
        }
    }

    [Test]
    public async Task TryRenewAsync_RP_61_DB_06_TransactionOpenedBeforeExpiry_ShouldReturnFalse()
    {
        var key = JobExecutionTestValues.TrashKey(JobExecutionTestValues.PublicId(1));
        var jobId = JobExecutionTestValues.PublicId(11);
        await using var observer = await database!.OpenConnectionAsync();
        var now = await JobExecutionTestDatabase.GetDatabaseTimeAsync(observer);
        var expiry = now.AddSeconds(1);
        var seed = JobExecutionSeeds.Processing(
            key, jobId, expiry.AddSeconds(-70), expiry.AddSeconds(-60), expiry, attempt: 2);
        var before = await database.SeedAsync(seed);

        await using var scope = database.CreateScope();
        Captured<bool> renewCall = null!;
        var executed = await scope.Executor.ExecuteAsync(async ct =>
        {
            await scope.Context.Database.ExecuteSqlRawAsync("SELECT 1", ct);
            await JobExecutionTestLocking.WaitUntilDatabaseTimeAfterAsync(observer, expiry, ct);
            renewCall = await PortCall.CaptureAsync(
                token => scope.Executions.TryRenewAsync(
                    new JobLease(jobId, 2, TimeSpan.FromSeconds(60)), token), ct);
            return renewCall.Result is { IsSuccess: true } ? PortCall.Commit() : PortCall.Rollback();
        }, IsolationLevel.ReadCommitted);
        Assert.That(executed.IsSuccess, Is.True, executed.ToString());
        Assert.That(renewCall.Value(), Is.False);
        var after = await database.FindRowAsync(key);
        JobExecutionTestAssertions.AssertRowsEqual(before, after!);
    }

    [Test]
    public async Task TryRenewAsync_RP_61_DB_07_SubMicrosecondDuration_ShouldThrowArgumentException()
    {
        var key = JobExecutionTestValues.TrashKey(JobExecutionTestValues.PublicId(1));
        var jobId = JobExecutionTestValues.PublicId(11);
        var now = await database!.GetDatabaseTimeAsync();
        var before = await database.SeedAsync(ProcessingSeed(key, jobId, now, expired: false, attempt: 2));
        var duration = TimeSpan.FromSeconds(60) + TimeSpan.FromTicks(1);

        await using var scope = database.CreateScope();
        using var recorder = new NpgsqlCommandRecorder();
        Captured<bool> renewCall = null!;
        int commandCount = -1;
        var executed = await scope.Executor.ExecuteAsync(async ct =>
        {
            recorder.Clear();
            renewCall = await PortCall.CaptureAsync(
                token => scope.Executions.TryRenewAsync(new JobLease(jobId, 2, duration), token), ct);
            commandCount = recorder.CommandCount;
            return PortCall.Commit();
        }, IsolationLevel.ReadCommitted);
        Assert.That(executed.IsSuccess, Is.True, executed.ToString());
        renewCall.RequireException<ArgumentException>();
        Assert.That(commandCount, Is.Zero, "Sub-microsecond duration must be rejected before SQL.");
        var after = await database.FindRowAsync(key);
        JobExecutionTestAssertions.AssertRowsEqual(before, after!);
    }

    [Test]
    public async Task TryRenewAsync_RP_61_DB_07_MicrosecondDuration_ShouldStoreExactLease()
    {
        var key = JobExecutionTestValues.TrashKey(JobExecutionTestValues.PublicId(1));
        var jobId = JobExecutionTestValues.PublicId(11);
        var now = await database!.GetDatabaseTimeAsync();
        var before = await database.SeedAsync(ProcessingSeed(key, jobId, now, expired: false, attempt: 2));
        var duration = TimeSpan.FromSeconds(60) + TimeSpan.FromTicks(10);

        await using var scope = database.CreateScope();
        Captured<bool> renewCall = null!;
        var executed = await scope.Executor.ExecuteAsync(async ct =>
        {
            renewCall = await PortCall.CaptureAsync(
                token => scope.Executions.TryRenewAsync(new JobLease(jobId, 2, duration), token), ct);
            return renewCall.Result is { IsSuccess: true } ? PortCall.Commit() : PortCall.Rollback();
        }, IsolationLevel.ReadCommitted);
        Assert.That(executed.IsSuccess, Is.True, executed.ToString());
        Assert.That(renewCall.Value(), Is.True);

        var row = await database.FindRowAsync(key);
        Assert.That(row, Is.Not.Null);
        Assert.That(row!.LeaseExpiresAt!.Value - row.HeartbeatAt, Is.EqualTo(duration));
        var expected = before with { HeartbeatAt = row.HeartbeatAt, LeaseExpiresAt = row.LeaseExpiresAt };
        JobExecutionTestAssertions.AssertRowsEqual(expected, row);
    }

    private async Task<(JobExecutionRow Row, Guid CallJobId)> SeedLostLeaseAsync(
        JobExecutionKey key, Guid jobId, LostLease lostLease)
    {
        var started = JobExecutionTestValues.BaseTime;
        var now = await database!.GetDatabaseTimeAsync();
        JobExecutionSeed seed;
        Guid callJobId = jobId;
        switch (lostLease)
        {
            case LostLease.ExpiredByMillisecond:
                var leaseExpiresAt = now.AddMilliseconds(-1);
                var heartbeatAt = leaseExpiresAt.AddSeconds(-60);
                seed = JobExecutionSeeds.Processing(
                    key, jobId, heartbeatAt.AddSeconds(-10), heartbeatAt, leaseExpiresAt, attempt: 2);
                break;
            case LostLease.TakenOver:
                seed = ProcessingSeed(key, jobId, now, expired: false, attempt: 3);
                break;
            case LostLease.Succeeded:
                seed = JobExecutionSeeds.Succeeded(
                    key, jobId, started, started.AddSeconds(5), started.AddSeconds(10),
                    """{"ok":true}""", attempt: 2);
                break;
            case LostLease.Failed:
                seed = JobExecutionSeeds.Failed(
                    key, jobId, JobExecutionTestValues.PublicId(31), started, started.AddSeconds(5),
                    started.AddSeconds(10), attempt: 2);
                break;
            case LostLease.Dead:
                seed = JobExecutionSeeds.Dead(
                    key, jobId, JobExecutionTestValues.PublicId(31), JobExecutionTestValues.LegacyDeadLetterId,
                    started, started.AddSeconds(5), started.AddSeconds(10), attempt: 2);
                break;
            case LostLease.UnknownJobId:
                seed = ProcessingSeed(key, jobId, now, expired: false, attempt: 2);
                callJobId = JobExecutionTestValues.PublicId(12);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(lostLease), lostLease, null);
        }

        return (await database.SeedAsync(seed), callJobId);
    }
}
