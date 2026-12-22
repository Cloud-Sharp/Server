using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence.Workers;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Workers;
using CloudSharp.Core.UseCases.Workers.Dtos;
using FluentResults;
using NUnit.Framework;
using static CloudSharp.Core.Tests.UseCases.Workers.WorkerJobTestData;

namespace CloudSharp.Core.Tests.UseCases.Workers;

public sealed partial class ExecuteWorkerJobUseCaseTests
{
    [Test]
    [Property("CaseId", "WK-01-27")]
    public async Task ExecuteAsync_ShouldUseClockForTransactionalTimestampsInsteadOfObservedAt()
    {
        var harness = new WorkerJobTestHarness();
        var observedAt = Now.AddMinutes(2);
        var completedAt = Now.AddSeconds(5);
        harness.Repository.EnqueueLockRead(observedAt: observedAt);
        var handler = harness.RegisterNotificationHandler();
        handler.Enqueue((_, _, _) =>
        {
            harness.Clock.SetUtcNow(completedAt);
            return Task.FromResult(Result.Ok<JobOutcome>(new JobOutcome.Succeeded()));
        });

        var result = await harness.ExecuteWorkerJob.ExecuteAsync(DefaultNotificationCommand());

        WorkerJobAssertions.AssertAck(result, JobAckReason.Succeeded);
        var execution = harness.Repository.StageCalls.Single().Execution;
        Assert.Multiple(() =>
        {
            Assert.That(observedAt, Is.Not.EqualTo(Now));
            Assert.That(completedAt, Is.Not.EqualTo(observedAt));
            Assert.That(execution.StartedAt, Is.EqualTo(Now));
            Assert.That(execution.CompletedAt, Is.EqualTo(completedAt));
            Assert.That(execution.HeartbeatAt, Is.EqualTo(Now));
        });
    }

    [Test]
    [Property("CaseId", "WK-01-28")]
    public async Task ExecuteAsync_ShouldHoldDependencyUnavailableWhenHeartbeatRenewalFails()
    {
        var harness = new WorkerJobTestHarness();
        var slot = new AcquiredSlot();
        EnqueueLeasedStart(harness, slot);
        var handler = harness.RegisterTrashHandler();
        handler.Enqueue((_, _, _) =>
        {
            harness.Heartbeat.FailRenewal();
            return Task.FromResult(Result.Ok<JobOutcome>(new JobOutcome.Succeeded()));
        });

        var result = await harness.ExecuteWorkerJob.ExecuteAsync(DefaultTrashCommand());

        WorkerJobAssertions.AssertHold(result, JobHoldReason.DependencyUnavailable);
        Assert.Multiple(() =>
        {
            Assert.That(harness.Heartbeat.CurrentRun!.StopCallCount, Is.EqualTo(1));
            Assert.That(harness.Repository.ReadCalls, Has.Count.EqualTo(1));
            Assert.That(harness.Repository.FinishCalls, Is.Empty);
            Assert.That(harness.Repository.StageCalls, Is.Empty);
        });
    }

    [TestCase("leased")]
    [TestCase("transactional")]
    [Property("CaseId", "WK-01-29")]
    public async Task ExecuteAsync_ShouldQuarantineInvalidSuccessfulResultSummary(string mode)
    {
        var harness = new WorkerJobTestHarness();
        var slot = new AcquiredSlot();
        RecordingJobHandler handler;
        if (mode == "leased")
        {
            EnqueueLeasedStart(harness, slot);
            harness.Repository.EnqueueRead(() => slot.Require());
            harness.Repository.EnqueueFinish(completion =>
                FailedFrom(completion, slot.Require().Delivery, Now, slot.Require().JobId));
            handler = harness.RegisterTrashHandler();
        }
        else
        {
            harness.Repository.EnqueueLockRead();
            harness.Repository.EnqueueLockRead();
            handler = harness.RegisterNotificationHandler();
        }

        handler.EnqueueOutcome(new JobOutcome.Succeeded("[]"));
        var command = mode == "leased" ? DefaultTrashCommand() : DefaultNotificationCommand();

        var result = await harness.ExecuteWorkerJob.ExecuteAsync(command);

        var failure = WorkerJobAssertions.AssertDeadLetter(result);
        Assert.That(failure.ErrorCode, Is.EqualTo(ErrorCodes.Job.ProcessingFailed));
        if (mode == "leased")
        {
            var completion = harness.Repository.FinishCalls.Single().Completion as JobCompletion.Failed;
            Assert.That(completion, Is.Not.Null);
            Assert.That(completion!.ErrorCode, Is.EqualTo(ErrorCodes.Job.ProcessingFailed));
        }
        else
        {
            var execution = harness.Repository.StageCalls.Single().Execution;
            Assert.Multiple(() =>
            {
                Assert.That(execution.Status, Is.EqualTo(JobExecutionStatus.Failed));
                Assert.That(execution.LastErrorCode, Is.EqualTo(ErrorCodes.Job.ProcessingFailed));
                Assert.That(execution.ResultJson, Is.Null);
                Assert.That(harness.Transactions.RollbackCount, Is.EqualTo(1));
            });
        }
    }

    [Test]
    [Property("CaseId", "WK-01-30")]
    public async Task ExecuteAsync_ShouldReuseHandlerJobIdAndCreateNewFailureIdAfterRollback()
    {
        var harness = new WorkerJobTestHarness();
        harness.Repository.EnqueueLockRead();
        harness.Repository.EnqueueLockRead();
        var handler = harness.RegisterNotificationHandler();
        handler.EnqueueOutcome(new JobOutcome.Failed(ErrorCodes.Common.ResourceNotFound));

        var result = await harness.ExecuteWorkerJob.ExecuteAsync(DefaultNotificationCommand());

        WorkerJobAssertions.AssertDeadLetter(result);
        var context = handler.Calls.Single().Context;
        var execution = harness.Repository.StageCalls.Single().Execution;
        Assert.Multiple(() =>
        {
            Assert.That(execution.JobId, Is.EqualTo(context.JobId));
            Assert.That(execution.FailureId, Is.Not.Null);
            WorkerJobAssertions.AssertPublicId(execution.FailureId!.Value);
            Assert.That(execution.FailureId.Value, Is.Not.EqualTo(context.JobId));
            Assert.That(harness.Transactions.RollbackCount, Is.EqualTo(1));
            Assert.That(harness.Transactions.CommitCount, Is.EqualTo(1));
        });
    }

    [Test]
    [Property("CaseId", "WK-01-31")]
    public async Task ExecuteAsync_ShouldPreferTranslatedDependencyFailureOverPermanentErrors()
    {
        var harness = new WorkerJobTestHarness();
        var slot = new AcquiredSlot();
        EnqueueLeasedStart(harness, slot);
        var handler = harness.RegisterTrashHandler();
        handler.EnqueueResult(Result.Fail<JobOutcome>(new IError[]
        {
            CommonError.ResourceNotFound(),
            CommonError.DependencyUnavailable(),
        }));

        var result = await harness.ExecuteWorkerJob.ExecuteAsync(DefaultTrashCommand());

        WorkerJobAssertions.AssertHold(result, JobHoldReason.DependencyUnavailable);
        Assert.Multiple(() =>
        {
            Assert.That(harness.Repository.ReadCalls, Has.Count.EqualTo(1));
            Assert.That(harness.Repository.FinishCalls, Is.Empty);
            Assert.That(harness.Repository.StageCalls, Is.Empty);
        });
    }
}
