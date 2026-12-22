using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Workers;
using CloudSharp.Core.Messaging;
using CloudSharp.Core.UseCases.Workers.Dtos;
using FluentResults;
using NUnit.Framework;
using static CloudSharp.Core.Tests.UseCases.Workers.WorkerJobTestData;

namespace CloudSharp.Core.Tests.UseCases.Workers;

public sealed partial class ExecuteWorkerJobUseCaseTests
{
    [Test]
    [Property("CaseId", "WK-01-21")]
    public async Task ExecuteAsync_ShouldStageTransactionalSuccessWithHandlerAndCommit()
    {
        var harness = new WorkerJobTestHarness();
        harness.Repository.EnqueueLockRead();
        var handler = harness.RegisterNotificationHandler();
        var command = DefaultNotificationCommand();

        var result = await harness.ExecuteWorkerJob.ExecuteAsync(command);

        WorkerJobAssertions.AssertAck(result, JobAckReason.Succeeded);
        var stage = harness.Repository.StageCalls.Single();
        var execution = stage.Execution;
        var call = handler.Calls.Single();
        Assert.Multiple(() =>
        {
            Assert.That(call.Context.JobId, Is.EqualTo(execution.JobId));
            Assert.That(call.Context.Attempt, Is.EqualTo(1));
            Assert.That(call.Context.ConsumerGroup, Is.EqualTo(NotificationGroup));
            Assert.That(call.Context.ConsumerName, Is.EqualTo(NotificationConsumer));
            Assert.That(call.Context.SourceEventId, Is.EqualTo(EventId));
            WorkerJobAssertions.AssertPublicId(call.Context.JobId);
            Assert.That(execution.Key, Is.EqualTo(new JobExecutionKey(EventId, NotificationGroup)));
            Assert.That(execution.Delivery.SourceMessageId, Is.EqualTo(DefaultMessageId));
            Assert.That(execution.Delivery.ConsumerName, Is.EqualTo(NotificationConsumer));
            Assert.That(execution.Delivery.JobType, Is.EqualTo(NotificationEventType));
            Assert.That(execution.Delivery.JobVersion, Is.EqualTo(2));
            Assert.That(execution.Status, Is.EqualTo(JobExecutionStatus.Succeeded));
            Assert.That(execution.Attempt, Is.EqualTo(1));
            Assert.That(execution.LeaseExpiresAt, Is.Null);
            Assert.That(execution.FailureId, Is.Null);
            Assert.That(execution.LastErrorCode, Is.Null);
            Assert.That(execution.ResultJson, Is.Null);
            Assert.That(execution.StartedAt, Is.EqualTo(Now));
            Assert.That(execution.CompletedAt, Is.EqualTo(Now));
            Assert.That(harness.Repository.LockReadCalls, Has.Count.EqualTo(1));
            Assert.That(harness.Repository.LockReadCalls[0].Key,
                Is.EqualTo(new JobExecutionKey(EventId, NotificationGroup)));
            Assert.That(harness.Repository.ReadCalls, Is.Empty);
            Assert.That(harness.Repository.StageCalls, Has.Count.EqualTo(1));
            Assert.That(harness.Repository.AcquireCalls, Is.Empty);
            Assert.That(harness.Repository.FinishCalls, Is.Empty);
            Assert.That(harness.Repository.ConfirmCalls, Is.Empty);
            Assert.That(harness.Heartbeat.Starts, Is.Empty);
            Assert.That(harness.UnitOfWork.SaveChangesCallCount, Is.EqualTo(1));
            Assert.That(harness.Transactions.CommitCount, Is.EqualTo(1));
            Assert.That(harness.Transactions.RollbackCount, Is.Zero);
            Assert.That(harness.Transactions.TransactionCount, Is.EqualTo(1));
            Assert.That(call.TransactionId, Is.EqualTo(1));
            Assert.That(stage.TransactionId, Is.EqualTo(1));
            Assert.That(harness.Repository.LockReadCalls[0].TransactionId, Is.EqualTo(1));
        });
        WorkerJobAssertions.AssertOrdered(harness.Log.Entries,
            "transaction.begin:1", "tx1:repo.lock-read", "tx1:handler.handle", "tx1:repo.stage-outcome",
            "tx1:unit-of-work.save", "transaction.commit:1");
    }

    private static IEnumerable<TestCaseData> NotificationFailureCases()
    {
        yield return new TestCaseData("failed-outcome", ErrorCodes.Common.ResourceNotFound)
            .SetName("Failed RESOURCE_NOT_FOUND");
        yield return new TestCaseData("deferred", ErrorCodes.Job.ProcessingFailed)
            .SetName("Deferred");
        yield return new TestCaseData("null-success", ErrorCodes.Job.ProcessingFailed)
            .SetName("Success with null value");
        yield return new TestCaseData("invalid-operation", ErrorCodes.Job.ProcessingFailed)
            .SetName("InvalidOperationException");
    }

    private static void EnqueueNotificationFailure(
        RecordingJobHandler handler, string label)
    {
        switch (label)
        {
            case "failed-outcome":
                handler.EnqueueOutcome(new JobOutcome.Failed(ErrorCodes.Common.ResourceNotFound));
                break;
            case "deferred":
                handler.EnqueueOutcome(new JobOutcome.Deferred());
                break;
            case "null-success":
                handler.EnqueueResult(Result.Ok<JobOutcome>(null!));
                break;
            case "invalid-operation":
                handler.EnqueueException(new InvalidOperationException("handler failed"));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(label));
        }
    }

    [TestCaseSource(nameof(NotificationFailureCases))]
    [Property("CaseId", "WK-01-22")]
    public async Task ExecuteAsync_ShouldRollbackThenStageAndCommitNotificationFailure(
        string label, string expectedCode)
    {
        var harness = new WorkerJobTestHarness();
        harness.Repository.EnqueueLockRead();
        harness.Repository.EnqueueLockRead();
        var handler = harness.RegisterNotificationHandler();
        EnqueueNotificationFailure(handler, label);

        var result = await harness.ExecuteWorkerJob.ExecuteAsync(DefaultNotificationCommand());

        var failure = WorkerJobAssertions.AssertDeadLetter(result);
        var stage = harness.Repository.StageCalls.Single();
        var execution = stage.Execution;
        Assert.Multiple(() =>
        {
            Assert.That(harness.Repository.LockReadCalls, Has.Count.EqualTo(2));
            Assert.That(harness.Repository.LockReadCalls.Select(call => call.Key),
                Is.All.EqualTo(new JobExecutionKey(EventId, NotificationGroup)));
            Assert.That(harness.Repository.LockReadCalls[0].TransactionId, Is.EqualTo(1));
            Assert.That(harness.Repository.LockReadCalls[1].TransactionId, Is.EqualTo(2));
            Assert.That(handler.Calls, Has.Count.EqualTo(1));
            Assert.That(handler.Calls[0].TransactionId, Is.EqualTo(1));
            WorkerJobAssertions.AssertPublicId(handler.Calls[0].Context.JobId);
            Assert.That(stage.TransactionId, Is.EqualTo(2));
            Assert.That(execution.Key, Is.EqualTo(new JobExecutionKey(EventId, NotificationGroup)));
            Assert.That(execution.Delivery.SourceMessageId, Is.EqualTo(DefaultMessageId));
            Assert.That(execution.Delivery.ConsumerName, Is.EqualTo(NotificationConsumer));
            Assert.That(execution.Delivery.JobType, Is.EqualTo(NotificationEventType));
            Assert.That(execution.Delivery.JobVersion, Is.EqualTo(2));
            Assert.That(execution.Status, Is.EqualTo(JobExecutionStatus.Failed));
            Assert.That(execution.Attempt, Is.EqualTo(1));
            Assert.That(execution.LeaseExpiresAt, Is.Null);
            Assert.That(execution.FailureId, Is.Not.Null);
            WorkerJobAssertions.AssertPublicId(execution.FailureId!.Value);
            Assert.That(execution.LastErrorCode, Is.EqualTo(expectedCode));
            Assert.That(execution.ResultJson, Is.Null);
            Assert.That(execution.StartedAt, Is.EqualTo(Now));
            Assert.That(execution.CompletedAt, Is.EqualTo(Now));
            Assert.That(harness.UnitOfWork.SaveChangesCallCount, Is.EqualTo(1));
            Assert.That(harness.Transactions.TransactionCount, Is.EqualTo(2));
            Assert.That(harness.Transactions.RollbackCount, Is.EqualTo(1));
            Assert.That(harness.Transactions.CommitCount, Is.EqualTo(1));
            Assert.That(harness.Repository.ReadCalls, Is.Empty);
            Assert.That(harness.Repository.AcquireCalls, Is.Empty);
            Assert.That(harness.Repository.FinishCalls, Is.Empty);
            Assert.That(harness.Heartbeat.Starts, Is.Empty);
        });
        Assert.Multiple(() =>
        {
            Assert.That(failure.Key, Is.EqualTo(new JobExecutionKey(EventId, NotificationGroup)));
            Assert.That(failure.JobId, Is.EqualTo(execution.JobId));
            Assert.That(failure.Attempt, Is.EqualTo(1));
            Assert.That(failure.FailureId, Is.EqualTo(execution.FailureId!.Value));
            Assert.That(failure.FailedAt, Is.EqualTo(Now));
            Assert.That(failure.ErrorCode, Is.EqualTo(expectedCode));
            Assert.That(failure.SourceMessageId, Is.EqualTo(DefaultMessageId));
        });
        WorkerJobAssertions.AssertOrdered(harness.Log.Entries,
            "transaction.begin:1", "tx1:repo.lock-read", "tx1:handler.handle", "transaction.rollback:1",
            "transaction.begin:2", "tx2:repo.lock-read", "tx2:repo.stage-outcome", "tx2:unit-of-work.save",
            "transaction.commit:2");
        Assert.Multiple(() =>
        {
            Assert.That(harness.Log.Entries, Does.Not.Contain("tx1:repo.stage-outcome"));
            Assert.That(harness.Log.Entries, Does.Not.Contain("tx1:unit-of-work.save"));
        });
    }

    private static IEnumerable<TestCaseData> CompetingNotificationHistoryCases()
    {
        yield return new TestCaseData("succeeded").SetName("Another delivery SUCCEEDED");
        yield return new TestCaseData("dead").SetName("Another delivery DEAD");
        yield return new TestCaseData("failed").SetName("Another delivery FAILED");
    }

    [TestCaseSource(nameof(CompetingNotificationHistoryCases))]
    [Property("CaseId", "WK-01-23")]
    public async Task ExecuteAsync_ShouldRespectHistoryCommittedBetweenRollbackAndFailureRecording(
        string status)
    {
        var harness = new WorkerJobTestHarness();
        harness.Repository.EnqueueLockRead();
        var completedAt = Now.AddMinutes(-1);
        var delivery = NotificationDelivery(OldMessageId, NotificationConsumer, 2);
        var history = status switch
        {
            "succeeded" => Succeeded(delivery, JobId, 1, completedAt),
            "dead" => Dead(delivery, JobId, FailureId, 1, completedAt),
            "failed" => Failed(delivery, JobId, FailureId, 1, completedAt, ErrorCodes.Common.ResourceNotFound),
            _ => throw new ArgumentOutOfRangeException(nameof(status)),
        };
        harness.Repository.EnqueueLockRead(history);
        var handler = harness.RegisterNotificationHandler();
        handler.EnqueueOutcome(new JobOutcome.Failed(ErrorCodes.Common.ResourceNotFound));

        var result = await harness.ExecuteWorkerJob.ExecuteAsync(DefaultNotificationCommand());

        if (status == "failed")
        {
            var failure = WorkerJobAssertions.AssertDeadLetter(result);
            Assert.Multiple(() =>
            {
                Assert.That(failure.Key, Is.EqualTo(new JobExecutionKey(EventId, NotificationGroup)));
                Assert.That(failure.JobId, Is.EqualTo(JobId));
                Assert.That(failure.Attempt, Is.EqualTo(1));
                Assert.That(failure.FailureId, Is.EqualTo(FailureId));
                Assert.That(failure.FailedAt, Is.EqualTo(completedAt));
                Assert.That(failure.ErrorCode, Is.EqualTo(ErrorCodes.Common.ResourceNotFound));
                Assert.That(failure.SourceMessageId, Is.EqualTo(OldMessageId));
            });
        }
        else
        {
            WorkerJobAssertions.AssertAck(result, JobAckReason.AlreadyCompleted);
        }

        Assert.Multiple(() =>
        {
            Assert.That(harness.Repository.LockReadCalls, Has.Count.EqualTo(2));
            Assert.That(harness.Repository.LockReadCalls.Select(call => call.Key),
                Is.All.EqualTo(new JobExecutionKey(EventId, NotificationGroup)));
            Assert.That(harness.Repository.StageCalls, Is.Empty);
            Assert.That(harness.UnitOfWork.SaveChangesCallCount, Is.Zero);
            Assert.That(harness.Transactions.RollbackCount, Is.EqualTo(1));
            Assert.That(handler.Calls, Has.Count.EqualTo(1));
            Assert.That(harness.Repository.ReadCalls, Is.Empty);
            Assert.That(harness.Repository.AcquireCalls, Is.Empty);
            Assert.That(harness.Repository.FinishCalls, Is.Empty);
            Assert.That(harness.Heartbeat.Starts, Is.Empty);
        });
        WorkerJobAssertions.AssertOrdered(harness.Log.Entries,
            "transaction.begin:1", "tx1:repo.lock-read", "tx1:handler.handle", "transaction.rollback:1",
            "transaction.begin:2", "tx2:repo.lock-read");
    }

    private static IEnumerable<TestCaseData> NotificationTransientCases()
    {
        yield return new TestCaseData("result-fail-dependency").SetName("Result.Fail containing DEPENDENCY_UNAVAILABLE");
        yield return new TestCaseData("failed-dependency").SetName("Failed DEPENDENCY_UNAVAILABLE");
    }

    [TestCaseSource(nameof(NotificationTransientCases))]
    [Property("CaseId", "WK-01-24")]
    public async Task ExecuteAsync_ShouldRollbackNotificationAndHoldDependencyUnavailable(string label)
    {
        var harness = new WorkerJobTestHarness();
        harness.Repository.EnqueueLockRead();
        var handler = harness.RegisterNotificationHandler();
        if (label == "result-fail-dependency")
        {
            handler.EnqueueResult(Result.Fail<JobOutcome>(new IError[]
            {
                new Error("Resource missing.").WithMetadata("ErrorCode", ErrorCodes.Common.ResourceNotFound),
                new Error("Dependency down.").WithMetadata("ErrorCode", ErrorCodes.Common.DependencyUnavailable),
            }));
        }
        else
        {
            handler.EnqueueOutcome(new JobOutcome.Failed(ErrorCodes.Common.DependencyUnavailable));
        }

        var result = await harness.ExecuteWorkerJob.ExecuteAsync(DefaultNotificationCommand());

        WorkerJobAssertions.AssertHold(result, JobHoldReason.DependencyUnavailable);
        Assert.Multiple(() =>
        {
            Assert.That(harness.Repository.LockReadCalls, Has.Count.EqualTo(1));
            Assert.That(harness.Repository.StageCalls, Is.Empty);
            Assert.That(harness.UnitOfWork.SaveChangesCallCount, Is.Zero);
            Assert.That(harness.Transactions.RollbackCount, Is.EqualTo(1));
            Assert.That(harness.Transactions.TransactionCount, Is.EqualTo(1));
            Assert.That(harness.Transactions.CommitCount, Is.Zero);
            Assert.That(handler.Calls, Has.Count.EqualTo(1));
            Assert.That(harness.Repository.ReadCalls, Is.Empty);
            Assert.That(harness.Repository.AcquireCalls, Is.Empty);
            Assert.That(harness.Repository.FinishCalls, Is.Empty);
            Assert.That(harness.Heartbeat.Starts, Is.Empty);
        });
    }

    private static IEnumerable<TestCaseData> TransactionalContractFailureCases()
    {
        yield return new TestCaseData("body-null", ErrorCodes.Job.SchemaUnsupported, 2, true)
            .SetName("Null body");
        yield return new TestCaseData("body-version", ErrorCodes.Job.SchemaUnsupported, 2, true)
            .SetName("Unsupported body version");
        yield return new TestCaseData("handler-missing", ErrorCodes.Job.HandlerNotFound, 1, false)
            .SetName("Missing handler");
    }

    [TestCaseSource(nameof(TransactionalContractFailureCases))]
    [Property("CaseId", "WK-01-25")]
    public async Task ExecuteAsync_ShouldStageTransactionalFailureForInvalidBodyOrMissingHandler(
        string label, string expectedCode, int expectedJobVersion, bool handlerRegistered)
    {
        var harness = new WorkerJobTestHarness();
        harness.Repository.EnqueueLockRead();
        var handler = handlerRegistered ? harness.RegisterNotificationHandler() : null;
        var message = label switch
        {
            "body-null" => null,
            "body-version" => FileScanFailed(EventId, eventVersion: 2),
            "handler-missing" => FileScanFailed(EventId),
            _ => throw new ArgumentOutOfRangeException(nameof(label)),
        };
        var command = NotificationCommand(EventId, NotificationEventType, message);

        var result = await harness.ExecuteWorkerJob.ExecuteAsync(command);

        var failure = WorkerJobAssertions.AssertDeadLetter(result);
        var stage = harness.Repository.StageCalls.Single();
        var execution = stage.Execution;
        if (handler is not null)
        {
            Assert.That(handler.Calls, Is.Empty);
        }

        Assert.Multiple(() =>
        {
            Assert.That(harness.Handlers.Lookups, Has.Count.EqualTo(1));
            Assert.That(harness.Handlers.Lookups[0].ConsumerGroup, Is.EqualTo(NotificationGroup));
            Assert.That(harness.Handlers.Lookups[0].EventType, Is.EqualTo(NotificationEventType));
            Assert.That(harness.Repository.LockReadCalls, Has.Count.EqualTo(1));
            Assert.That(harness.Repository.LockReadCalls[0].Key,
                Is.EqualTo(new JobExecutionKey(EventId, NotificationGroup)));
            Assert.That(stage.TransactionId, Is.EqualTo(1));
            Assert.That(execution.Key, Is.EqualTo(new JobExecutionKey(EventId, NotificationGroup)));
            Assert.That(execution.Delivery.SourceMessageId, Is.EqualTo(DefaultMessageId));
            Assert.That(execution.Delivery.ConsumerName, Is.EqualTo(NotificationConsumer));
            Assert.That(execution.Delivery.JobType, Is.EqualTo(NotificationEventType));
            Assert.That(execution.Delivery.JobVersion, Is.EqualTo(expectedJobVersion));
            Assert.That(execution.Status, Is.EqualTo(JobExecutionStatus.Failed));
            Assert.That(execution.Attempt, Is.EqualTo(1));
            Assert.That(execution.LeaseExpiresAt, Is.Null);
            Assert.That(execution.FailureId, Is.Not.Null);
            WorkerJobAssertions.AssertPublicId(execution.FailureId!.Value);
            Assert.That(execution.LastErrorCode, Is.EqualTo(expectedCode));
            Assert.That(execution.ResultJson, Is.Null);
            Assert.That(execution.StartedAt, Is.EqualTo(Now));
            Assert.That(execution.CompletedAt, Is.EqualTo(Now));
            Assert.That(harness.UnitOfWork.SaveChangesCallCount, Is.EqualTo(1));
            Assert.That(harness.Transactions.CommitCount, Is.EqualTo(1));
            Assert.That(harness.Transactions.RollbackCount, Is.Zero);
            Assert.That(harness.Transactions.TransactionCount, Is.EqualTo(1));
            Assert.That(harness.Repository.ReadCalls, Is.Empty);
            Assert.That(harness.Repository.AcquireCalls, Is.Empty);
            Assert.That(harness.Repository.FinishCalls, Is.Empty);
            Assert.That(harness.Heartbeat.Starts, Is.Empty);
        });
        Assert.Multiple(() =>
        {
            Assert.That(failure.Key, Is.EqualTo(new JobExecutionKey(EventId, NotificationGroup)));
            Assert.That(failure.JobId, Is.EqualTo(execution.JobId));
            Assert.That(failure.Attempt, Is.EqualTo(1));
            Assert.That(failure.FailureId, Is.EqualTo(execution.FailureId!.Value));
            Assert.That(failure.FailedAt, Is.EqualTo(Now));
            Assert.That(failure.ErrorCode, Is.EqualTo(expectedCode));
            Assert.That(failure.SourceMessageId, Is.EqualTo(DefaultMessageId));
        });
        WorkerJobAssertions.AssertOrdered(harness.Log.Entries,
            "transaction.begin:1", "tx1:repo.lock-read", "tx1:repo.stage-outcome", "tx1:unit-of-work.save",
            "transaction.commit:1");
        Assert.That(harness.Log.Entries.Any(entry => entry.EndsWith("handler.handle", StringComparison.Ordinal)),
            Is.False);
    }
}
