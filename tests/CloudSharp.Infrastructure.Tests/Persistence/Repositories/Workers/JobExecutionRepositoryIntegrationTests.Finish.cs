using System.Data;
using CloudSharp.Core.Abstractions.Persistence.Workers;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Workers;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Workers;

// RP-62 TryFinishAsync: 같은 회차의 성공·실패 확정, 점유 상실의 null, 인계와의 경합, 실패 전파.
public sealed partial class JobExecutionRepositoryIntegrationTests
{
    /// <summary>null로 바꾸지 않고 전파할 실패다.</summary>
    public enum FinishFailure
    {
        DuplicateFailureId,
        Canceled,
        SessionTerminated,
    }

    [Test]
    public async Task TryFinishAsync_RP_62_DB_01_WithoutActiveTransaction_ShouldThrowWithoutChange()
    {
        var key = JobExecutionTestValues.TrashKey(JobExecutionTestValues.PublicId(1));
        var jobId = JobExecutionTestValues.PublicId(11);
        var seeded = await SeedActiveProcessingAsync(key, jobId, attempt: 2);

        await using var scope = database!.CreateScope();
        var call = await PortCall.CaptureAsync(
            ct => scope.Executions.TryFinishAsync(
                JobExecutionTestValues.Succeeded(
                    JobExecutionTestValues.Lease(jobId, 2), null), ct));

        call.RequireException<InvalidOperationException>();
        var after = await database.FindRowAsync(key);
        JobExecutionTestAssertions.AssertRowsEqual(seeded.Row, after!);
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task TryFinishAsync_RP_62_DB_02_Succeeded_ShouldCompleteAtStatementTime(bool withResultJson)
    {
        var key = JobExecutionTestValues.TrashKey(JobExecutionTestValues.PublicId(1));
        var jobId = JobExecutionTestValues.PublicId(11);
        var seeded = await SeedActiveProcessingAsync(
            key,
            jobId,
            attempt: 2,
            consumerName: "trash-w2",
            sourceStreamId: JobExecutionTestValues.TrashNextMessageId);
        var resultJson = withResultJson ? """{"processed":2,"ok":true}""" : null;
        var outboxBefore = await database!.CountOutboxRowsAsync();

        await using var scope = database.CreateScope();
        await using var observer = await database.OpenConnectionAsync();
        Captured<WorkerJobExecution?> finishCall = null!;
        DateTimeOffset beforeTime = default;
        DateTimeOffset afterTime = default;
        var executed = await scope.Executor.ExecuteAsync(async ct =>
        {
            await scope.Context.Database.ExecuteSqlRawAsync("SELECT pg_sleep(0.2)", ct);
            beforeTime = await JobExecutionTestDatabase.GetDatabaseTimeAsync(observer, ct);
            finishCall = await PortCall.CaptureAsync(
                token => scope.Executions.TryFinishAsync(
                    JobExecutionTestValues.Succeeded(
                        JobExecutionTestValues.Lease(jobId, 2), resultJson), token), ct);
            afterTime = await JobExecutionTestDatabase.GetDatabaseTimeAsync(observer, ct);
            return finishCall.Result is { IsSuccess: true, Value: not null }
                ? PortCall.Commit()
                : PortCall.Rollback();
        }, IsolationLevel.ReadCommitted);
        Assert.That(executed.IsSuccess, Is.True, executed.ToString());

        var execution = finishCall.Value();
        Assert.That(execution, Is.Not.Null);
        var completedAt = execution!.CompletedAt!.Value;
        Assert.Multiple(() =>
        {
            Assert.That(execution.Id, Is.EqualTo(seeded.Row.Id));
            Assert.That(execution.JobId, Is.EqualTo(jobId));
            Assert.That(execution.Status, Is.EqualTo(JobExecutionStatus.Succeeded));
            Assert.That(execution.Attempt, Is.EqualTo(2));
            Assert.That(execution.LeaseExpiresAt, Is.Null);
            Assert.That(execution.Lease, Is.Null);
            Assert.That(execution.FailureId, Is.Null);
            Assert.That(execution.LastErrorCode, Is.Null);
            Assert.That(execution.DlqMessageId, Is.Null);
            Assert.That(execution.HeartbeatAt, Is.EqualTo(seeded.Row.HeartbeatAt));
            Assert.That(execution.StartedAt, Is.EqualTo(seeded.Row.StartedAt));
            Assert.That(execution.Delivery.ConsumerName, Is.EqualTo("trash-w2"));
            Assert.That(execution.Delivery.SourceMessageId, Is.EqualTo(JobExecutionTestValues.TrashNextMessageId));
        });
        JobExecutionTestAssertions.AssertTimestampInRange(completedAt, beforeTime, afterTime, "CompletedAt");
        JobExecutionTestAssertions.AssertJsonEqual(resultJson, execution.ResultJson, "result_json");

        var row = await database.FindRowAsync(key);
        Assert.That(row, Is.Not.Null);
        JobExecutionTestAssertions.AssertMatchesRow(execution, row!);
        JobExecutionTestAssertions.AssertJsonEqual(resultJson, row!.ResultJson, "stored result_json");
        Assert.That(row.ResultJson is null, Is.EqualTo(!withResultJson));
        var expected = seeded.Row with
        {
            Status = JobExecutionStatusLabels.Succeeded,
            CompletedAt = row.CompletedAt,
            LeaseExpiresAt = null,
            ResultJson = row.ResultJson,
        };
        JobExecutionTestAssertions.AssertRowsEqual(expected, row);
        Assert.Multiple(() =>
        {
            Assert.That(row.HeartbeatAt, Is.EqualTo(seeded.Row.HeartbeatAt));
            Assert.That(row.Attempt, Is.EqualTo(2));
            Assert.That(row.ConsumerName, Is.EqualTo("trash-w2"));
            Assert.That(row.SourceStreamId, Is.EqualTo(JobExecutionTestValues.TrashNextMessageId));
        });

        await using var readerScope = database.CreateScope();
        var readCall = await PortCall.CaptureAsync(ct => readerScope.Executions.ReadAsync(key, ct));
        var read = readCall.Value();
        Assert.That(read.Execution, Is.Not.Null);
        JobExecutionTestAssertions.AssertEquivalentExecution(execution, read.Execution!);
        JobExecutionTestAssertions.AssertMatchesRow(read.Execution!, row);
        Assert.That(await database.CountOutboxRowsAsync(), Is.EqualTo(outboxBefore));
    }

    [Test]
    public async Task TryFinishAsync_RP_62_DB_03_Failed_ShouldKeepFinishingAttemptValues()
    {
        var key = JobExecutionTestValues.TrashKey(JobExecutionTestValues.PublicId(1));
        var jobId = JobExecutionTestValues.PublicId(11);
        var seeded = await SeedActiveProcessingAsync(
            key,
            jobId,
            attempt: 2,
            sourceStreamId: JobExecutionTestValues.TrashNextMessageId);
        var failureId = JobExecutionTestValues.PublicId(31);
        const string errorCode = "RESOURCE_NOT_FOUND";

        await using var scope = database!.CreateScope();
        await using var observer = await database.OpenConnectionAsync();
        Captured<WorkerJobExecution?> finishCall = null!;
        DateTimeOffset beforeTime = default;
        DateTimeOffset afterTime = default;
        var executed = await scope.Executor.ExecuteAsync(async ct =>
        {
            await scope.Context.Database.ExecuteSqlRawAsync("SELECT pg_sleep(0.2)", ct);
            beforeTime = await JobExecutionTestDatabase.GetDatabaseTimeAsync(observer, ct);
            finishCall = await PortCall.CaptureAsync(
                token => scope.Executions.TryFinishAsync(
                    JobExecutionTestValues.Failed(
                        JobExecutionTestValues.Lease(jobId, 2), failureId, errorCode), token), ct);
            afterTime = await JobExecutionTestDatabase.GetDatabaseTimeAsync(observer, ct);
            return finishCall.Result is { IsSuccess: true, Value: not null }
                ? PortCall.Commit()
                : PortCall.Rollback();
        }, IsolationLevel.ReadCommitted);
        Assert.That(executed.IsSuccess, Is.True, executed.ToString());

        var execution = finishCall.Value();
        Assert.That(execution, Is.Not.Null);
        var completedAt = execution!.CompletedAt!.Value;
        Assert.Multiple(() =>
        {
            Assert.That(execution.Status, Is.EqualTo(JobExecutionStatus.Failed));
            Assert.That(execution.FailureId, Is.EqualTo(failureId));
            Assert.That(execution.LastErrorCode, Is.EqualTo(errorCode));
            Assert.That(execution.LeaseExpiresAt, Is.Null);
            Assert.That(execution.ResultJson, Is.Null);
            Assert.That(execution.DlqMessageId, Is.Null);
            Assert.That(execution.Attempt, Is.EqualTo(2));
            Assert.That(execution.HeartbeatAt, Is.EqualTo(seeded.Row.HeartbeatAt));
            Assert.That(execution.Delivery.SourceMessageId,
                Is.EqualTo(JobExecutionTestValues.TrashNextMessageId));
        });
        JobExecutionTestAssertions.AssertTimestampInRange(completedAt, beforeTime, afterTime, "CompletedAt");

        var row = await database.FindRowAsync(key);
        Assert.That(row, Is.Not.Null);
        JobExecutionTestAssertions.AssertMatchesRow(execution, row!);
        var expected = seeded.Row with
        {
            Status = JobExecutionStatusLabels.Failed,
            CompletedAt = row!.CompletedAt,
            LeaseExpiresAt = null,
            FailureId = failureId,
            LastErrorCode = errorCode,
            ResultJson = null,
        };
        JobExecutionTestAssertions.AssertRowsEqual(expected, row);
        Assert.Multiple(() =>
        {
            Assert.That(row!.SourceStreamId, Is.EqualTo(JobExecutionTestValues.TrashNextMessageId));
            Assert.That(execution.Delivery.SourceMessageId, Is.EqualTo(row.SourceStreamId));
        });
    }

    [Test]
    public async Task TryFinishAsync_RP_62_DB_04_LostLease_ShouldReturnNullWithoutChange(
        [Values] LostLease lostLease, [Values] CompletionKind completion)
    {
        var key = JobExecutionTestValues.TrashKey(JobExecutionTestValues.PublicId(1));
        var jobId = JobExecutionTestValues.PublicId(11);
        var seeded = await SeedLostLeaseAsync(key, jobId, lostLease);
        var lease = JobExecutionTestValues.Lease(seeded.CallJobId, 2);
        JobCompletion jobCompletion = completion == CompletionKind.Succeeded
            ? JobExecutionTestValues.Succeeded(lease, null)
            : JobExecutionTestValues.Failed(lease, JobExecutionTestValues.PublicId(32), "JOB_PROCESSING_FAILED");

        await using var scope = database!.CreateScope();
        Captured<WorkerJobExecution?> finishCall = null!;
        var executed = await scope.Executor.ExecuteAsync(async ct =>
        {
            finishCall = await PortCall.CaptureAsync(
                token => scope.Executions.TryFinishAsync(jobCompletion, token), ct);
            return finishCall.Result is { IsSuccess: true } ? PortCall.Commit() : PortCall.Rollback();
        }, IsolationLevel.ReadCommitted);
        Assert.That(executed.IsSuccess, Is.True, executed.ToString());
        Assert.That(finishCall.Value(), Is.Null);
        var after = await database.FindRowAsync(key);
        JobExecutionTestAssertions.AssertRowsEqual(seeded.Row, after!);
    }

    [TestCase(TransactionEnding.Commit)]
    [TestCase(TransactionEnding.Rollback)]
    public async Task TryFinishAsync_RP_62_DB_05_FinishThenTakeOver_ShouldKeepOneOutcome(TransactionEnding finishEnding)
    {
        var key = JobExecutionTestValues.TrashKey(JobExecutionTestValues.PublicId(1));
        var jobId = JobExecutionTestValues.PublicId(11);
        await using var observer = await database!.OpenConnectionAsync();
        var now = await JobExecutionTestDatabase.GetDatabaseTimeAsync(observer);
        var expiry = now.AddSeconds(2);
        var seed = JobExecutionSeeds.Processing(
            key, jobId, expiry.AddSeconds(-70), expiry.AddSeconds(-60), expiry, attempt: 2);
        await database.SeedAsync(seed);

        await using var scopeA = database.CreateScope();
        await using var scopeB = database.CreateScope();
        var heldA = await JobExecutionTestLocking.BeginTransactionAsync(scopeA);
        HeldJobTransaction? heldB = null;
        PendingCall<WorkerJobExecution?>? pendingB = null;
        try
        {
            var finishCall = await PortCall.CaptureAsync(
                ct => scopeA.Executions.TryFinishAsync(
                    JobExecutionTestValues.Succeeded(JobExecutionTestValues.Lease(jobId, 2), null), ct));
            var finished = finishCall.Value();
            Assert.That(finished, Is.Not.Null);
            Assert.Multiple(() =>
            {
                Assert.That(finished!.Status, Is.EqualTo(JobExecutionStatus.Succeeded));
                Assert.That(finished.Attempt, Is.EqualTo(2));
            });

            await JobExecutionTestLocking.WaitUntilDatabaseTimeAfterAsync(observer, expiry);

            heldB = await JobExecutionTestLocking.BeginTransactionAsync(scopeB);
            var claim = JobExecutionTestValues.TakeOver(
                JobExecutionTestValues.TrashDelivery(
                    key, sourceMessageId: JobExecutionTestValues.TrashNextMessageId, consumerName: "trash-w2"),
                jobId, 2, expiry);
            pendingB = JobExecutionTestLocking.StartCall(
                heldB.BackendPid, ct => scopeB.Executions.TryAcquireAsync(claim, ct));
            await JobExecutionTestLocking.WaitUntilBlockedByAsync(observer, pendingB, heldA.BackendPid);

            await heldA.EndAsync(finishEnding);
            var bCall = await pendingB.Task.WaitAsync(JobExecutionTestDatabase.Timeout);
            var bExecution = bCall.Value();
            await heldB.CommitAsync();

            var row = await database.FindRowAsync(key);
            Assert.That(row, Is.Not.Null);
            if (finishEnding == TransactionEnding.Commit)
            {
                Assert.That(bExecution, Is.Null);
                JobExecutionTestAssertions.AssertMatchesRow(finished!, row!);
                Assert.Multiple(() =>
                {
                    Assert.That(row!.Status, Is.EqualTo(JobExecutionStatusLabels.Succeeded));
                    Assert.That(row.Attempt, Is.EqualTo(2));
                });
            }
            else
            {
                Assert.That(bExecution, Is.Not.Null);
                JobExecutionTestAssertions.AssertMatchesRow(bExecution!, row!);
                Assert.Multiple(() =>
                {
                    Assert.That(bExecution!.Attempt, Is.EqualTo(3));
                    Assert.That(bExecution.Status, Is.EqualTo(JobExecutionStatus.Processing));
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

    [TestCase(FinishFailure.DuplicateFailureId)]
    [TestCase(FinishFailure.Canceled)]
    [TestCase(FinishFailure.SessionTerminated)]
    public async Task TryFinishAsync_RP_62_DB_06_Failure_ShouldPropagateInsteadOfNull(FinishFailure failure)
    {
        if (failure == FinishFailure.DuplicateFailureId)
        {
            await VerifyDuplicateFailureIdAsync();
            return;
        }

        await VerifyFinishInterruptionAsync(failure);
    }

    [Test]
    public async Task TryFinishAsync_RP_62_DB_07_TransactionOpenedBeforeExpiry_ShouldReturnNull()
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
        Captured<WorkerJobExecution?> finishCall = null!;
        var executed = await scope.Executor.ExecuteAsync(async ct =>
        {
            var readCall = await PortCall.CaptureAsync(
                token => scope.Executions.ReadAsync(key, token), ct);
            if (readCall.Result is not { IsSuccess: true, Value.Execution: not null })
            {
                return PortCall.Rollback();
            }

            await JobExecutionTestLocking.WaitUntilDatabaseTimeAfterAsync(observer, expiry, ct);
            finishCall = await PortCall.CaptureAsync(
                token => scope.Executions.TryFinishAsync(
                    JobExecutionTestValues.Succeeded(JobExecutionTestValues.Lease(jobId, 2), null), token), ct);
            return finishCall.Result is { IsSuccess: true } ? PortCall.Commit() : PortCall.Rollback();
        }, IsolationLevel.ReadCommitted);
        Assert.That(executed.IsSuccess, Is.True, executed.ToString());
        Assert.That(finishCall.Value(), Is.Null);
        var after = await database.FindRowAsync(key);
        JobExecutionTestAssertions.AssertRowsEqual(before, after!);
    }

    private async Task<(JobExecutionSeed Seed, JobExecutionRow Row)> SeedActiveProcessingAsync(
        JobExecutionKey key,
        Guid jobId,
        int attempt = 1,
        string consumerName = JobExecutionTestValues.TrashConsumer,
        string sourceStreamId = JobExecutionTestValues.TrashMessageId,
        string jobType = JobExecutionTestValues.TrashJobType,
        int jobVersion = JobExecutionTestValues.TrashJobVersion)
    {
        var now = await database!.GetDatabaseTimeAsync();
        var leaseExpiresAt = now.AddSeconds(30);
        var heartbeatAt = leaseExpiresAt.AddSeconds(-60);
        var seed = JobExecutionSeeds.Processing(
            key, jobId, heartbeatAt.AddSeconds(-10), heartbeatAt, leaseExpiresAt,
            attempt, consumerName, sourceStreamId, jobType, jobVersion);
        return (seed, await database.SeedAsync(seed));
    }

    private async Task VerifyDuplicateFailureIdAsync()
    {
        var key = JobExecutionTestValues.TrashKey(JobExecutionTestValues.PublicId(1));
        var otherKey = JobExecutionTestValues.TrashKey(JobExecutionTestValues.PublicId(2));
        var jobId = JobExecutionTestValues.PublicId(11);
        var seeded = await SeedActiveProcessingAsync(key, jobId, attempt: 2);
        var failureId = JobExecutionTestValues.PublicId(31);
        var started = JobExecutionTestValues.BaseTime;
        var otherSeed = JobExecutionSeeds.Failed(
            otherKey, JobExecutionTestValues.PublicId(12), failureId, started, started.AddSeconds(5),
            started.AddSeconds(10));
        var otherBefore = await database!.SeedAsync(otherSeed);

        await using var scope = database.CreateScope();
        Captured<WorkerJobExecution?> finishCall = null!;
        var executed = await scope.Executor.ExecuteAsync(async ct =>
        {
            finishCall = await PortCall.CaptureAsync(
                token => scope.Executions.TryFinishAsync(
                    JobExecutionTestValues.Failed(
                        JobExecutionTestValues.Lease(jobId, 2), failureId, "JOB_PROCESSING_FAILED"), token), ct);
            return PortCall.Rollback();
        }, IsolationLevel.ReadCommitted);
        Assert.That(executed.IsFailed, Is.True);
        var postgres = finishCall.RequirePostgresError(PostgresErrorCodes.UniqueViolation);
        Assert.That(postgres.ConstraintName, Does.Contain("failure_id").IgnoreCase);

        var row = await database.FindRowAsync(key);
        Assert.That(row, Is.Not.Null);
        JobExecutionTestAssertions.AssertRowsEqual(seeded.Row, row!);
        Assert.That(row!.Status, Is.EqualTo(JobExecutionStatusLabels.Processing));
        var otherAfter = await database.FindRowAsync(otherKey);
        JobExecutionTestAssertions.AssertRowsEqual(otherBefore, otherAfter!);
    }

    private async Task VerifyFinishInterruptionAsync(FinishFailure failure)
    {
        var key = JobExecutionTestValues.TrashKey(JobExecutionTestValues.PublicId(1));
        var jobId = JobExecutionTestValues.PublicId(11);
        var seeded = await SeedActiveProcessingAsync(key, jobId, attempt: 2);

        await using var probe = await database!.OpenConnectionAsync();
        await using var scopeA = database.CreateScope();
        var rowLock = await JobExecutionTestLocking.HoldRowLockAsync(database, jobId);
        HeldJobTransaction? heldA = null;
        PendingCall<WorkerJobExecution?>? pendingA = null;
        using var cancellation = new CancellationTokenSource();
        try
        {
            heldA = await JobExecutionTestLocking.BeginTransactionAsync(scopeA);
            pendingA = JobExecutionTestLocking.StartCall(
                heldA.BackendPid,
                ct => scopeA.Executions.TryFinishAsync(
                    JobExecutionTestValues.Succeeded(JobExecutionTestValues.Lease(jobId, 2), null), ct),
                cancellation.Token);
            await JobExecutionTestLocking.WaitUntilBlockedByAsync(probe, pendingA, rowLock.BackendPid);

            if (failure == FinishFailure.Canceled)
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
            JobExecutionTestAssertions.AssertRowsEqual(seeded.Row, row!);
            Assert.That(row!.Status, Is.EqualTo(JobExecutionStatusLabels.Processing));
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
