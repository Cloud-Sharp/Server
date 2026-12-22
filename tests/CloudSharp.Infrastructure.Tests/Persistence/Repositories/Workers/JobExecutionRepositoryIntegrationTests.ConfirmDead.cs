using System.Data;
using CloudSharp.Core.Abstractions.Persistence.Workers;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Workers;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Workers;

// RP-63 TryConfirmDeadAsync: 같은 실패의 FAILED만 DEAD로 바꾸기, 기존 DLQ ID 보존, 동시 확정과 실패 전파.
public sealed partial class JobExecutionRepositoryIntegrationTests
{
    /// <summary>DEAD로 바꿀 FAILED 행의 형식이다.</summary>
    public enum FailedRowShape
    {
        LeasedGroup,
        LegacyNotification,
    }

    /// <summary>확인한 실패와 다른 행이나 입력이다.</summary>
    public enum DeadLetterMismatch
    {
        AlreadyDead,
        OtherFailureId,
        OtherAttempt,
        Succeeded,
        Processing,
        UnknownJobId,
    }

    [Test]
    public async Task TryConfirmDeadAsync_RP_63_DB_01_WithoutActiveTransaction_ShouldThrowWithoutChange()
    {
        var key = JobExecutionTestValues.TrashKey(JobExecutionTestValues.PublicId(1));
        var jobId = JobExecutionTestValues.PublicId(11);
        var failureId = JobExecutionTestValues.PublicId(31);
        var started = JobExecutionTestValues.BaseTime;
        var seed = JobExecutionSeeds.Failed(
            key, jobId, failureId, started, started.AddSeconds(5), started.AddSeconds(10), attempt: 2);
        var before = await database!.SeedAsync(seed);

        await using var scope = database.CreateScope();
        var call = await PortCall.CaptureAsync(
            ct => scope.Executions.TryConfirmDeadAsync(
                JobExecutionTestValues.Confirmation(
                    jobId, 2, failureId, JobExecutionTestValues.FirstDeadLetterId), ct));

        call.RequireException<InvalidOperationException>();
        var after = await database.FindRowAsync(key);
        JobExecutionTestAssertions.AssertRowsEqual(before, after!);
        Assert.Multiple(() =>
        {
            Assert.That(after!.Status, Is.EqualTo(JobExecutionStatusLabels.Failed));
            Assert.That(after.DlqMessageId, Is.Null);
        });
    }

    [TestCase(FailedRowShape.LeasedGroup)]
    [TestCase(FailedRowShape.LegacyNotification)]
    public async Task TryConfirmDeadAsync_RP_63_DB_02_SameFailure_ShouldStoreDeadLetterAndKeepFailure(FailedRowShape shape)
    {
        var eventId = JobExecutionTestValues.PublicId(1);
        var jobId = JobExecutionTestValues.PublicId(11);
        var failureId = JobExecutionTestValues.PublicId(31);
        var started = JobExecutionTestValues.BaseTime;
        var key = shape == FailedRowShape.LeasedGroup
            ? JobExecutionTestValues.TrashKey(eventId)
            : JobExecutionTestValues.NotificationKey(eventId);
        var seed = shape == FailedRowShape.LeasedGroup
            ? JobExecutionSeeds.Failed(
                key, jobId, failureId, started, started.AddSeconds(5), started.AddSeconds(10),
                JobExecutionTestValues.DefaultFailureCode, attempt: 2,
                consumerName: "trash-w2", sourceStreamId: JobExecutionTestValues.TrashNextMessageId)
            : JobExecutionSeeds.Failed(
                key, jobId, failureId, started, started, started.AddSeconds(5),
                JobExecutionTestValues.DefaultFailureCode, attempt: 1,
                consumerName: JobExecutionTestValues.NotificationConsumer,
                sourceStreamId: JobExecutionTestValues.TrashMessageId,
                jobType: JobExecutionTestValues.NotificationJobType,
                jobVersion: 1);
        var before = await database!.SeedAsync(seed);
        var outboxBefore = await database.CountOutboxRowsAsync();

        await using var scope = database.CreateScope();
        Captured<bool> confirmCall = null!;
        var executed = await scope.Executor.ExecuteAsync(async ct =>
        {
            confirmCall = await PortCall.CaptureAsync(
                token => scope.Executions.TryConfirmDeadAsync(
                    JobExecutionTestValues.Confirmation(
                        jobId, seed.Attempt, failureId, JobExecutionTestValues.FirstDeadLetterId), token), ct);
            return confirmCall.Result is { IsSuccess: true } ? PortCall.Commit() : PortCall.Rollback();
        }, IsolationLevel.ReadCommitted);
        Assert.That(executed.IsSuccess, Is.True, executed.ToString());
        Assert.That(confirmCall.Value(), Is.True);

        var row = await database.FindRowAsync(key);
        Assert.That(row, Is.Not.Null);
        var expected = before with
        {
            Status = JobExecutionStatusLabels.Dead,
            DlqMessageId = JobExecutionTestValues.FirstDeadLetterId,
        };
        JobExecutionTestAssertions.AssertRowsEqual(expected, row!);
        Assert.Multiple(() =>
        {
            Assert.That(row!.Status, Is.EqualTo(JobExecutionStatusLabels.Dead));
            Assert.That(row.DlqMessageId, Is.EqualTo(JobExecutionTestValues.FirstDeadLetterId));
            Assert.That(row.FailureId, Is.EqualTo(before.FailureId));
            Assert.That(row.LastErrorCode, Is.EqualTo(before.LastErrorCode));
            Assert.That(row.CompletedAt, Is.EqualTo(before.CompletedAt));
            Assert.That(row.SourceStreamId, Is.EqualTo(before.SourceStreamId));
            Assert.That(row.Attempt, Is.EqualTo(before.Attempt));
            Assert.That(row.HeartbeatAt, Is.EqualTo(before.HeartbeatAt));
        });

        await using var readerScope = database.CreateScope();
        var readCall = await PortCall.CaptureAsync(ct => readerScope.Executions.ReadAsync(key, ct));
        var read = readCall.Value();
        Assert.That(read.Execution, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(read.Execution!.Status, Is.EqualTo(JobExecutionStatus.Dead));
            Assert.That(read.Execution.FailureId, Is.EqualTo(failureId));
            Assert.That(read.Execution.LastErrorCode, Is.EqualTo(before.LastErrorCode));
            Assert.That(read.Execution.CompletedAt, Is.EqualTo(before.CompletedAt));
            Assert.That(read.Execution.DlqMessageId, Is.EqualTo(JobExecutionTestValues.FirstDeadLetterId));
        });
        JobExecutionTestAssertions.AssertMatchesRow(read.Execution!, row!);
        Assert.That(await database.CountOutboxRowsAsync(), Is.EqualTo(outboxBefore));
    }

    [TestCase(DeadLetterMismatch.AlreadyDead)]
    [TestCase(DeadLetterMismatch.OtherFailureId)]
    [TestCase(DeadLetterMismatch.OtherAttempt)]
    [TestCase(DeadLetterMismatch.Succeeded)]
    [TestCase(DeadLetterMismatch.Processing)]
    [TestCase(DeadLetterMismatch.UnknownJobId)]
    public async Task TryConfirmDeadAsync_RP_63_DB_03_Mismatch_ShouldReturnFalseWithoutChange(
        DeadLetterMismatch mismatch)
    {
        var key = JobExecutionTestValues.TrashKey(JobExecutionTestValues.PublicId(1));
        var jobId = JobExecutionTestValues.PublicId(11);
        var failureId = JobExecutionTestValues.PublicId(31);
        var confirmationJobId = jobId;
        var confirmationAttempt = 2;
        var confirmationFailureId = failureId;
        var started = JobExecutionTestValues.BaseTime;
        var now = await database!.GetDatabaseTimeAsync();
        JobExecutionSeed seed;
        switch (mismatch)
        {
            case DeadLetterMismatch.AlreadyDead:
                seed = JobExecutionSeeds.Dead(
                    key, jobId, failureId, JobExecutionTestValues.LegacyDeadLetterId,
                    started, started.AddSeconds(5), started.AddSeconds(10), attempt: 2);
                break;
            case DeadLetterMismatch.OtherFailureId:
                seed = JobExecutionSeeds.Failed(
                    key, jobId, JobExecutionTestValues.PublicId(32),
                    started, started.AddSeconds(5), started.AddSeconds(10), attempt: 2);
                confirmationFailureId = JobExecutionTestValues.PublicId(33);
                break;
            case DeadLetterMismatch.OtherAttempt:
                seed = JobExecutionSeeds.Failed(
                    key, jobId, failureId, started, started.AddSeconds(5), started.AddSeconds(10), attempt: 3);
                break;
            case DeadLetterMismatch.Succeeded:
                seed = JobExecutionSeeds.Succeeded(
                    key, jobId, started, started.AddSeconds(5), started.AddSeconds(10),
                    """{"ok":true}""", attempt: 2);
                break;
            case DeadLetterMismatch.Processing:
                seed = ProcessingSeed(key, jobId, now, expired: false, attempt: 2);
                break;
            case DeadLetterMismatch.UnknownJobId:
                seed = JobExecutionSeeds.Failed(
                    key, jobId, failureId, started, started.AddSeconds(5), started.AddSeconds(10), attempt: 2);
                confirmationJobId = JobExecutionTestValues.PublicId(12);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(mismatch), mismatch, null);
        }

        var before = await database.SeedAsync(seed);

        await using var scope = database.CreateScope();
        Captured<bool> confirmCall = null!;
        var executed = await scope.Executor.ExecuteAsync(async ct =>
        {
            confirmCall = await PortCall.CaptureAsync(
                token => scope.Executions.TryConfirmDeadAsync(
                    JobExecutionTestValues.Confirmation(
                        confirmationJobId, confirmationAttempt, confirmationFailureId,
                        JobExecutionTestValues.FirstDeadLetterId), token), ct);
            return confirmCall.Result is { IsSuccess: true } ? PortCall.Commit() : PortCall.Rollback();
        }, IsolationLevel.ReadCommitted);
        Assert.That(executed.IsSuccess, Is.True, executed.ToString());
        Assert.That(confirmCall.Value(), Is.False);
        var row = await database.FindRowAsync(key);
        Assert.That(row, Is.Not.Null);
        JobExecutionTestAssertions.AssertRowsEqual(before, row!);
        if (mismatch == DeadLetterMismatch.AlreadyDead)
        {
            Assert.That(row!.DlqMessageId, Is.EqualTo(JobExecutionTestValues.LegacyDeadLetterId));
        }
    }

    [TestCase(TransactionEnding.Commit)]
    [TestCase(TransactionEnding.Rollback)]
    public async Task TryConfirmDeadAsync_RP_63_DB_04_ConcurrentConfirmations_ShouldKeepOneDeadLetter(
        TransactionEnding firstEnding)
    {
        var key = JobExecutionTestValues.TrashKey(JobExecutionTestValues.PublicId(1));
        var jobId = JobExecutionTestValues.PublicId(11);
        var failureId = JobExecutionTestValues.PublicId(31);
        var started = JobExecutionTestValues.BaseTime;
        var seed = JobExecutionSeeds.Failed(
            key, jobId, failureId, started, started.AddSeconds(5), started.AddSeconds(10), attempt: 2);
        var before = await database!.SeedAsync(seed);

        await using var scopeA = database.CreateScope();
        await using var scopeB = database.CreateScope();
        await using var observer = await database.OpenConnectionAsync();
        var heldA = await JobExecutionTestLocking.BeginTransactionAsync(scopeA);
        HeldJobTransaction? heldB = null;
        PendingCall<bool>? pendingB = null;
        try
        {
            var aCall = await PortCall.CaptureAsync(
                ct => scopeA.Executions.TryConfirmDeadAsync(
                    JobExecutionTestValues.Confirmation(
                        jobId, 2, failureId, JobExecutionTestValues.FirstDeadLetterId), ct));
            Assert.That(aCall.Value(), Is.True);

            heldB = await JobExecutionTestLocking.BeginTransactionAsync(scopeB);
            pendingB = JobExecutionTestLocking.StartCall(
                heldB.BackendPid,
                ct => scopeB.Executions.TryConfirmDeadAsync(
                    JobExecutionTestValues.Confirmation(
                        jobId, 2, failureId, JobExecutionTestValues.SecondDeadLetterId), ct));
            await JobExecutionTestLocking.WaitUntilBlockedByAsync(observer, pendingB, heldA.BackendPid);

            await heldA.EndAsync(firstEnding);
            var bCall = await pendingB.Task.WaitAsync(JobExecutionTestDatabase.Timeout);
            var bConfirmed = bCall.Value();
            await heldB.CommitAsync();

            var row = await database.FindRowAsync(key);
            Assert.That(row, Is.Not.Null);
            if (firstEnding == TransactionEnding.Commit)
            {
                Assert.That(bConfirmed, Is.False);
                var expected = before with
                {
                    Status = JobExecutionStatusLabels.Dead,
                    DlqMessageId = JobExecutionTestValues.FirstDeadLetterId,
                };
                JobExecutionTestAssertions.AssertRowsEqual(expected, row!);
                Assert.Multiple(() =>
                {
                    Assert.That(row!.Status, Is.EqualTo(JobExecutionStatusLabels.Dead));
                    Assert.That(row.DlqMessageId, Is.EqualTo(JobExecutionTestValues.FirstDeadLetterId));
                });
            }
            else
            {
                Assert.That(bConfirmed, Is.True);
                var expected = before with
                {
                    Status = JobExecutionStatusLabels.Dead,
                    DlqMessageId = JobExecutionTestValues.SecondDeadLetterId,
                };
                JobExecutionTestAssertions.AssertRowsEqual(expected, row!);
                Assert.Multiple(() =>
                {
                    Assert.That(row!.Status, Is.EqualTo(JobExecutionStatusLabels.Dead));
                    Assert.That(row.DlqMessageId, Is.EqualTo(JobExecutionTestValues.SecondDeadLetterId));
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
    public async Task TryConfirmDeadAsync_RP_63_DB_05_InterruptedWhileBlocked_ShouldNotReturnFalse(
        CallInterruption interruption)
    {
        var key = JobExecutionTestValues.TrashKey(JobExecutionTestValues.PublicId(1));
        var jobId = JobExecutionTestValues.PublicId(11);
        var failureId = JobExecutionTestValues.PublicId(31);
        var started = JobExecutionTestValues.BaseTime;
        var seed = JobExecutionSeeds.Failed(
            key, jobId, failureId, started, started.AddSeconds(5), started.AddSeconds(10), attempt: 2);
        var before = await database!.SeedAsync(seed);

        await using var probe = await database.OpenConnectionAsync();
        await using var scopeA = database.CreateScope();
        var rowLock = await JobExecutionTestLocking.HoldRowLockAsync(database, jobId);
        HeldJobTransaction? heldA = null;
        PendingCall<bool>? pendingA = null;
        using var cancellation = new CancellationTokenSource();
        try
        {
            heldA = await JobExecutionTestLocking.BeginTransactionAsync(scopeA);
            pendingA = JobExecutionTestLocking.StartCall(
                heldA.BackendPid,
                ct => scopeA.Executions.TryConfirmDeadAsync(
                    JobExecutionTestValues.Confirmation(
                        jobId, 2, failureId, JobExecutionTestValues.FirstDeadLetterId), ct),
                cancellation.Token);
            await JobExecutionTestLocking.WaitUntilBlockedByAsync(probe, pendingA, rowLock.BackendPid);

            if (interruption == CallInterruption.Cancel)
            {
                await cancellation.CancelAsync();
                var interrupted = await pendingA.Task.WaitAsync(JobExecutionTestDatabase.Timeout);
                interrupted.RequireException<OperationCanceledException>(exact: false);
            }
            else
            {
                await JobExecutionTestLocking.TerminateSessionAsync(probe, heldA.BackendPid);
                var interrupted = await pendingA.Task.WaitAsync(JobExecutionTestDatabase.Timeout);
                interrupted.RequireErrorCode(ErrorCodes.Common.DependencyUnavailable);
            }

            await heldA.RollbackAsync();
            await rowLock.RollbackAsync();
            var row = await database.FindRowAsync(key);
            Assert.That(row, Is.Not.Null);
            JobExecutionTestAssertions.AssertRowsEqual(before, row!);
            Assert.Multiple(() =>
            {
                Assert.That(row!.Status, Is.EqualTo(JobExecutionStatusLabels.Failed));
                Assert.That(row.DlqMessageId, Is.Null);
            });
        }
        finally
        {
            await cancellation.CancelAsync();
            await rowLock.DisposeAsync();
            if (pendingA is not null)
            {
                await pendingA.AwaitQuietlyAsync();
            }

            if (heldA is not null)
            {
                await heldA.DisposeAsync();
            }
        }
    }
}
