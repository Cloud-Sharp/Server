using System.Data;
using System.Diagnostics;
using CloudSharp.Core.Abstractions.Persistence.Workers;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Workers;
using Dapper;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Workers;

// RP-58 LockAndReadAsync: NotificationJob과 같은 키의 트랜잭션 advisory lock, 잠금 뒤 별도 문으로 읽기.
public sealed partial class JobExecutionRepositoryIntegrationTests
{
    /// <summary>NotificationJob의 잠금 키와 겹치는지 확인하는 방향이다.</summary>
    public enum NotificationJobLockProbe
    {
        NotificationKeyWhileHeld,
        TrashKeyWhileHeld,
        NotificationJobHoldsFirst,
    }

    [Test]
    public async Task LockAndReadAsync_RP_58_DB_05_WithoutActiveTransaction_ShouldThrowWithoutLock()
    {
        var key = JobExecutionTestValues.NotificationKey(JobExecutionTestValues.PublicId(1));
        await using var scope = database!.CreateScope();
        await using var observer = await database.OpenConnectionAsync();
        var backendPid = await scope.GetBackendPidAsync();

        var call = await PortCall.CaptureAsync(ct => scope.Executions.LockAndReadAsync(key, ct));

        call.RequireException<InvalidOperationException>();
        Assert.That(await JobExecutionTestLocking.CountAdvisoryLocksAsync(observer, backendPid), Is.Zero);
        Assert.That(await database.CountRowsForKeyAsync(key), Is.Zero);
    }

    [TestCase(TransactionEnding.Commit)]
    [TestCase(TransactionEnding.Rollback)]
    public async Task LockAndReadAsync_RP_58_DB_06_SameKey_ShouldWaitThenReadLatestHistory(
        TransactionEnding holderEnding)
    {
        var key = JobExecutionTestValues.NotificationKey(JobExecutionTestValues.PublicId(1));
        var jobId = JobExecutionTestValues.PublicId(11);
        var delivery = JobExecutionTestValues.NotificationDelivery(key);
        var startedAt = JobExecutionTestDatabase.ClockNow;
        var completedAt = startedAt.AddSeconds(5);
        var execution = WorkerJobExecution.RecordTransactional(
            delivery, jobId, startedAt, completedAt, resultJson: """{"ok":true}""");
        Assert.That(execution.IsSuccess, Is.True, execution.ToString());
        Assert.That(execution.Value.FailureId, Is.Null);

        await using var scopeA = database!.CreateScope();
        await using var scopeB = database.CreateScope();
        await using var scopeC = database.CreateScope();
        await using var observer = await database.OpenConnectionAsync();
        var heldA = await JobExecutionTestLocking.BeginTransactionAsync(scopeA);
        HeldJobTransaction? heldB = null;
        PendingCall<JobExecutionRead>? pendingB = null;
        try
        {
            var readA = await PortCall.CaptureAsync(ct => scopeA.Executions.LockAndReadAsync(key, ct));
            var aValue = readA.Value();
            Assert.That(aValue.Execution, Is.Null);

            heldB = await JobExecutionTestLocking.BeginTransactionAsync(scopeB);
            pendingB = JobExecutionTestLocking.StartCall(
                heldB.BackendPid, ct => scopeB.Executions.LockAndReadAsync(key, ct));
            await JobExecutionTestLocking.WaitUntilBlockedByAsync(observer, pendingB, heldA.BackendPid);

            var readC = await scopeC.Executions.ReadAsync(key).WaitAsync(JobExecutionTestDatabase.Timeout);
            Assert.That(readC.IsSuccess, Is.True, readC.ToString());
            Assert.That(readC.Value.Execution, Is.Null);

            if (holderEnding == TransactionEnding.Commit)
            {
                var staged = await scopeA.Executions.StageOutcomeAsync(execution.Value);
                Assert.That(staged.IsSuccess, Is.True, staged.ToString());
                var saved = await scopeA.UnitOfWork.SaveChangesAsync();
                Assert.That(saved.IsSuccess, Is.True, saved.ToString());
                await heldA.CommitAsync();
            }
            else
            {
                await heldA.RollbackAsync();
            }

            var bResult = await pendingB.Task.WaitAsync(JobExecutionTestDatabase.Timeout);
            await heldB.RollbackAsync();
            var bValue = bResult.Value();
            if (holderEnding == TransactionEnding.Commit)
            {
                Assert.That(bValue.Execution, Is.Not.Null);
                Assert.That(bValue.Execution!.JobId, Is.EqualTo(jobId));
                Assert.That(bValue.Execution.Status, Is.EqualTo(JobExecutionStatus.Succeeded));
                Assert.That(bValue.Execution.Delivery, Is.EqualTo(delivery));
            }
            else
            {
                Assert.That(bValue.Execution, Is.Null);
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

    [Test]
    public async Task LockAndReadAsync_RP_58_DB_07_OtherKeysAndCommittedHolder_ShouldNotWait()
    {
        var heldKey = JobExecutionTestValues.NotificationKey(JobExecutionTestValues.PublicId(1));
        var otherTrash = JobExecutionTestValues.TrashKey(JobExecutionTestValues.PublicId(2));
        var otherNotification = JobExecutionTestValues.NotificationKey(JobExecutionTestValues.PublicId(3));

        await using var scopeA = database!.CreateScope();
        await using var observer = await database.OpenConnectionAsync();
        var heldA = await JobExecutionTestLocking.BeginTransactionAsync(scopeA);
        try
        {
            var readA = await PortCall.CaptureAsync(ct => scopeA.Executions.LockAndReadAsync(heldKey, ct));
            Assert.That(readA.Value().Execution, Is.Null);

            foreach (var key in new[] { otherTrash, otherNotification })
            {
                await using var scopeB = database.CreateScope();
                using var timeout = new CancellationTokenSource(JobExecutionTestDatabase.Timeout);
                var stopwatch = Stopwatch.StartNew();
                var otherCall = await PortCall.InTransactionAsync(
                    scopeB, ct => scopeB.Executions.LockAndReadAsync(key, ct),
                    cancellationToken: timeout.Token);
                stopwatch.Stop();
                var otherRead = otherCall.Value();
                Assert.Multiple(() =>
                {
                    Assert.That(otherRead.Execution, Is.Null);
                    Assert.That(stopwatch.Elapsed, Is.LessThan(JobExecutionTestDatabase.Timeout));
                });
            }

            await heldA.CommitAsync();
            Assert.That(await JobExecutionTestLocking.CountAdvisoryLocksAsync(observer, heldA.BackendPid), Is.Zero);

            await using var scopeC = database.CreateScope();
            using var finalTimeout = new CancellationTokenSource(JobExecutionTestDatabase.Timeout);
            var finalStopwatch = Stopwatch.StartNew();
            var finalCall = await PortCall.InTransactionAsync(
                scopeC, ct => scopeC.Executions.LockAndReadAsync(heldKey, ct),
                cancellationToken: finalTimeout.Token);
            finalStopwatch.Stop();
            Assert.Multiple(() =>
            {
                Assert.That(finalCall.Value().Execution, Is.Null);
                Assert.That(finalStopwatch.Elapsed, Is.LessThan(JobExecutionTestDatabase.Timeout));
            });
        }
        finally
        {
            await heldA.DisposeAsync();
        }
    }

    [TestCase(CallInterruption.Cancel)]
    [TestCase(CallInterruption.TerminateSession)]
    public async Task LockAndReadAsync_RP_58_DB_08_InterruptedWaiter_ShouldPropagateFailureAndReleaseRequest(
        CallInterruption interruption)
    {
        var key = JobExecutionTestValues.NotificationKey(JobExecutionTestValues.PublicId(1));
        await using var scopeA = database!.CreateScope();
        await using var scopeB = database.CreateScope();
        await using var scopeC = database.CreateScope();
        await using var observer = await database.OpenConnectionAsync();
        var heldA = await JobExecutionTestLocking.BeginTransactionAsync(scopeA);
        HeldJobTransaction? heldB = null;
        PendingCall<JobExecutionRead>? pendingB = null;
        using var cancellation = new CancellationTokenSource();
        try
        {
            var readA = await PortCall.CaptureAsync(ct => scopeA.Executions.LockAndReadAsync(key, ct));
            Assert.That(readA.Value().Execution, Is.Null);

            heldB = await JobExecutionTestLocking.BeginTransactionAsync(scopeB);
            pendingB = JobExecutionTestLocking.StartCall(
                heldB.BackendPid, ct => scopeB.Executions.LockAndReadAsync(key, ct), cancellation.Token);
            await JobExecutionTestLocking.WaitUntilBlockedByAsync(observer, pendingB, heldA.BackendPid);

            if (interruption == CallInterruption.Cancel)
            {
                await cancellation.CancelAsync();
                var interrupted = await pendingB.Task.WaitAsync(JobExecutionTestDatabase.Timeout);
                interrupted.RequireException<OperationCanceledException>(exact: false);
                await heldB.RollbackAsync();
            }
            else
            {
                await JobExecutionTestLocking.TerminateSessionAsync(observer, heldB.BackendPid);
                var interrupted = await pendingB.Task.WaitAsync(JobExecutionTestDatabase.Timeout);
                interrupted.RequireErrorCode(ErrorCodes.Common.DependencyUnavailable);
                await heldB.RollbackAsync();
            }

            await heldA.CommitAsync();

            using var timeout = new CancellationTokenSource(JobExecutionTestDatabase.Timeout);
            var stopwatch = Stopwatch.StartNew();
            var cCall = await PortCall.InTransactionAsync(
                scopeC, ct => scopeC.Executions.LockAndReadAsync(key, ct),
                cancellationToken: timeout.Token);
            stopwatch.Stop();
            Assert.Multiple(() =>
            {
                Assert.That(cCall.Value().Execution, Is.Null);
                Assert.That(stopwatch.Elapsed, Is.LessThan(JobExecutionTestDatabase.Timeout));
            });
        }
        finally
        {
            await cancellation.CancelAsync();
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

    [TestCase(NotificationJobLockProbe.NotificationKeyWhileHeld)]
    [TestCase(NotificationJobLockProbe.TrashKeyWhileHeld)]
    [TestCase(NotificationJobLockProbe.NotificationJobHoldsFirst)]
    public async Task LockAndReadAsync_RP_58_DB_09_NotificationJobKey_ShouldShareAdvisoryLock(
        NotificationJobLockProbe probe)
    {
        if (probe == NotificationJobLockProbe.NotificationJobHoldsFirst)
        {
            await VerifyNotificationJobHoldsFirstAsync();
            return;
        }

        var key = probe == NotificationJobLockProbe.NotificationKeyWhileHeld
            ? JobExecutionTestValues.NotificationKey(JobExecutionTestValues.PublicId(1))
            : JobExecutionTestValues.TrashKey(JobExecutionTestValues.PublicId(1));
        var lockKey = JobExecutionTestLocking.NotificationJobLockKey(key);
        await using var scopeA = database!.CreateScope();
        await using var observer = await database.OpenConnectionAsync();
        var heldA = await JobExecutionTestLocking.BeginTransactionAsync(scopeA);
        try
        {
            var readA = await PortCall.CaptureAsync(ct => scopeA.Executions.LockAndReadAsync(key, ct));
            Assert.That(readA.Value().Execution, Is.Null);

            await using (var transaction = await observer.BeginTransactionAsync(IsolationLevel.ReadCommitted))
            {
                var heldTry = await JobExecutionTestLocking.TryAdvisoryXactLockAsync(observer, transaction, lockKey);
                Assert.That(heldTry, Is.False, "NotificationJob key must be held by LockAndReadAsync.");
                await transaction.RollbackAsync();
            }

            await heldA.CommitAsync();

            await using (var transaction = await observer.BeginTransactionAsync(IsolationLevel.ReadCommitted))
            {
                var releasedTry = await JobExecutionTestLocking.TryAdvisoryXactLockAsync(observer, transaction, lockKey);
                Assert.That(releasedTry, Is.True, "NotificationJob key must be released after commit.");
                await transaction.RollbackAsync();
            }
        }
        finally
        {
            await heldA.DisposeAsync();
        }
    }

    private async Task VerifyNotificationJobHoldsFirstAsync()
    {
        var key = JobExecutionTestValues.NotificationKey(JobExecutionTestValues.PublicId(1));
        var lockKey = JobExecutionTestLocking.NotificationJobLockKey(key);
        await using var holder = await database!.OpenConnectionAsync();
        await using var observer = await database.OpenConnectionAsync();
        await using var scopeB = database.CreateScope();
        var holderTransaction = await holder.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        await JobExecutionTestLocking.AcquireAdvisoryXactLockAsync(holder, holderTransaction, lockKey);
        var holderPid = await holder.QuerySingleAsync<int>(new CommandDefinition(
            "SELECT pg_backend_pid()", transaction: holderTransaction));
        HeldJobTransaction? heldB = null;
        PendingCall<JobExecutionRead>? pendingB = null;
        try
        {
            heldB = await JobExecutionTestLocking.BeginTransactionAsync(scopeB);
            pendingB = JobExecutionTestLocking.StartCall(
                heldB.BackendPid, ct => scopeB.Executions.LockAndReadAsync(key, ct));
            await JobExecutionTestLocking.WaitUntilBlockedByAsync(observer, pendingB, holderPid);

            await holderTransaction.CommitAsync();
            var bCall = await pendingB.Task.WaitAsync(JobExecutionTestDatabase.Timeout);
            var bRead = bCall.Value();
            Assert.That(bRead.Execution, Is.Null);
            await heldB.RollbackAsync();
        }
        finally
        {
            await holderTransaction.DisposeAsync();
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
}
