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
    [Property("CaseId", "WK-01-15")]
    public async Task ExecuteAsync_ShouldWaitForHeartbeatShutdownThenConfirmSuccessWithNotice()
    {
        var harness = new WorkerJobTestHarness();
        var slot = new AcquiredSlot();
        EnqueueLeasedStart(harness, slot);
        harness.Heartbeat.HoldPendingRenewalOnStop = true;
        var notice = new JobNotice(JobNoticeLevel.Warning, "TRASH_COMPLETED_WITH_WARNINGS");
        var handler = harness.RegisterTrashHandler();
        handler.Enqueue((_, _, _) =>
        {
            harness.Clock.SetUtcNow(Now.AddSeconds(10));
            return Task.FromResult(Result.Ok<JobOutcome>(new JobOutcome.Succeeded(ResultJson, notice)));
        });
        harness.Repository.EnqueueRead(
            () => Processing(
                slot.Require().Delivery, slot.Require().JobId, 1,
                startedAt: slot.Require().StartedAt,
                heartbeatAt: Now.AddSeconds(10),
                leaseExpiresAt: Now.AddSeconds(70)),
            Now.AddSeconds(10));
        harness.Repository.EnqueueFinish(completion =>
            SucceededFrom(completion, slot.Require().Delivery, Now.AddSeconds(10), slot.Require().JobId));

        var execution = harness.ExecuteWorkerJob.ExecuteAsync(DefaultTrashCommand());
        var run = await harness.Heartbeat.RunStarted.Task;
        await run.StopStarted.Task;

        Assert.That(run.PendingRenewalCompletion, Is.Not.Null);
        Assert.That(harness.Repository.ReadCalls, Has.Count.EqualTo(1));
        Assert.That(harness.Log.Entries, Does.Contain("heartbeat.pending-renewal-wait"));
        run.CompletePendingRenewal();
        var result = await execution;

        WorkerJobAssertions.AssertAck(result, JobAckReason.Succeeded, notice);
        var initialLease = slot.Require().Lease;
        Assert.That(initialLease, Is.Not.Null);
        var finish = harness.Repository.FinishCalls.Single().Completion as JobCompletion.Succeeded;
        Assert.That(finish, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(finish!.Lease, Is.EqualTo(initialLease!.Value));
            Assert.That(finish.ResultJson, Is.EqualTo(ResultJson));
        });
        Assert.Multiple(() =>
        {
            Assert.That(run.StopCallCount, Is.EqualTo(1));
            Assert.That(run.NewRenewalsStopped, Is.True);
            Assert.That(run.StopSucceededCount, Is.EqualTo(1));
            Assert.That(run.Outcome, Is.EqualTo(JobHeartbeatOutcome.Stopped));
            Assert.That(harness.Repository.ReadCalls, Has.Count.EqualTo(2));
            Assert.That(harness.Repository.ReadCalls[1].TransactionId,
                Is.EqualTo(harness.Repository.FinishCalls[0].TransactionId));
            Assert.That(harness.Repository.ReadCalls[1].TransactionId,
                Is.Not.EqualTo(harness.Repository.ReadCalls[0].TransactionId));
            Assert.That(harness.Repository.StageCalls, Is.Empty);
            Assert.That(harness.UnitOfWork.SaveChangesCallCount, Is.Zero);
        });
        WorkerJobAssertions.AssertOrdered(harness.Log.Entries,
            "transaction.begin:1", "tx1:repo.read", "tx1:repo.acquire.start", "transaction.commit:1",
            "heartbeat.start", "handler.handle", "heartbeat.stop", "heartbeat.pending-renewal-wait",
            "heartbeat.pending-renewal-finished", "transaction.begin:2", "tx2:repo.read", "tx2:repo.finish",
            "transaction.commit:2");
    }

    private static Result<JobOutcome> PermanentFailureResult(string label) => label switch
    {
        "failed-outcome" => Result.Ok<JobOutcome>(new JobOutcome.Failed(ErrorCodes.Common.ResourceNotFound)),
        "result-fail-sequence" => Result.Fail<JobOutcome>(new IError[]
        {
            new Error("No error code."),
            new Error("Lease lost.").WithMetadata("ErrorCode", ErrorCodes.Job.LeaseLost),
            new Error("Duplicate.").WithMetadata("ErrorCode", ErrorCodes.Job.Duplicate),
            new Error("Handler missing.").WithMetadata("ErrorCode", ErrorCodes.Job.HandlerNotFound),
            new Error("Custom failure.").WithMetadata("ErrorCode", "CUSTOM_FAILURE"),
            new Error("Resource missing.").WithMetadata("ErrorCode", ErrorCodes.Common.ResourceNotFound),
            new Error("Precondition failed.").WithMetadata("ErrorCode", ErrorCodes.Common.PreconditionFailed),
        }),
        _ => throw new ArgumentOutOfRangeException(nameof(label)),
    };

    [TestCase("failed-outcome")]
    [TestCase("result-fail-sequence")]
    [Property("CaseId", "WK-01-16")]
    public async Task ExecuteAsync_ShouldConfirmPermanentFailureWithSelectedErrorCode(string label)
    {
        var harness = new WorkerJobTestHarness();
        var slot = new AcquiredSlot();
        EnqueueLeasedStart(harness, slot);
        harness.Repository.EnqueueRead(() => slot.Require());
        harness.Repository.EnqueueFinish(completion =>
            FailedFrom(completion, slot.Require().Delivery, Now.AddSeconds(5), slot.Require().JobId));
        var handler = harness.RegisterTrashHandler();
        handler.EnqueueResult(PermanentFailureResult(label));

        var result = await harness.ExecuteWorkerJob.ExecuteAsync(DefaultTrashCommand());

        var failure = WorkerJobAssertions.AssertDeadLetter(result);
        var finish = harness.Repository.FinishCalls.Single().Completion as JobCompletion.Failed;
        Assert.That(finish, Is.Not.Null);
        var failedCompletion = finish!;
        Assert.Multiple(() =>
        {
            Assert.That(failedCompletion.Lease, Is.EqualTo(slot.Require().Lease));
            Assert.That(failedCompletion.ErrorCode, Is.EqualTo(ErrorCodes.Common.ResourceNotFound));
            WorkerJobAssertions.AssertPublicId(failedCompletion.FailureId);
        });
        Assert.Multiple(() =>
        {
            Assert.That(failure.Key, Is.EqualTo(new JobExecutionKey(EventId, TrashGroup)));
            Assert.That(failure.JobId, Is.EqualTo(slot.Require().JobId));
            Assert.That(failure.Attempt, Is.EqualTo(1));
            Assert.That(failure.FailureId, Is.EqualTo(failedCompletion.FailureId));
            Assert.That(failure.FailedAt, Is.EqualTo(Now.AddSeconds(5)));
            Assert.That(failure.ErrorCode, Is.EqualTo(ErrorCodes.Common.ResourceNotFound));
            Assert.That(failure.SourceMessageId, Is.EqualTo(DefaultMessageId));
            Assert.That(harness.Repository.StageCalls, Is.Empty);
            Assert.That(harness.UnitOfWork.SaveChangesCallCount, Is.Zero);
        });
        WorkerJobAssertions.AssertOrdered(harness.Log.Entries,
            "handler.handle", "heartbeat.stop", "transaction.begin:2", "tx2:repo.read", "tx2:repo.finish",
            "transaction.commit:2");
    }

    private static IEnumerable<TestCaseData> UnclassifiedFailureCases()
    {
        yield return new TestCaseData("no-allowed-code").SetName("Result.Fail without allowed code");
        yield return new TestCaseData("lowercase-failed").SetName("Failed with lowercase code");
        yield return new TestCaseData("null-success").SetName("Success with null value");
        yield return new TestCaseData("invalid-operation").SetName("InvalidOperationException");
        yield return new TestCaseData("unrelated-cancellation").SetName("Unrelated OperationCanceledException");
    }

    private static void EnqueueUnclassifiedFailure(RecordingJobHandler handler, string label)
    {
        switch (label)
        {
            case "no-allowed-code":
                handler.EnqueueResult(Result.Fail<JobOutcome>(new IError[]
                {
                    new Error("Unrecognized.").WithMetadata("ErrorCode", "CUSTOM_FAILURE"),
                    new Error("No code."),
                }));
                break;
            case "lowercase-failed":
                handler.EnqueueOutcome(new JobOutcome.Failed("resource_not_found"));
                break;
            case "null-success":
                handler.EnqueueResult(Result.Ok<JobOutcome>(null!));
                break;
            case "invalid-operation":
                handler.EnqueueException(new InvalidOperationException("handler failed"));
                break;
            case "unrelated-cancellation":
                handler.EnqueueException(new OperationCanceledException("handler cancelled"));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(label));
        }
    }

    [TestCaseSource(nameof(UnclassifiedFailureCases))]
    [Property("CaseId", "WK-01-17")]
    public async Task ExecuteAsync_ShouldConfirmUnclassifiedHandlerFailureAsProcessingFailed(string label)
    {
        var harness = new WorkerJobTestHarness();
        var slot = new AcquiredSlot();
        EnqueueLeasedStart(harness, slot);
        harness.Repository.EnqueueRead(() => slot.Require());
        harness.Repository.EnqueueFinish(completion =>
            FailedFrom(completion, slot.Require().Delivery, Now, slot.Require().JobId));
        var handler = harness.RegisterTrashHandler();
        EnqueueUnclassifiedFailure(handler, label);

        var result = await harness.ExecuteWorkerJob.ExecuteAsync(DefaultTrashCommand());

        var failure = WorkerJobAssertions.AssertDeadLetter(result);
        var finish = harness.Repository.FinishCalls.Single().Completion as JobCompletion.Failed;
        Assert.That(finish, Is.Not.Null);
        var failedCompletion = finish!;
        Assert.Multiple(() =>
        {
            Assert.That(failedCompletion.Lease, Is.EqualTo(slot.Require().Lease));
            Assert.That(failedCompletion.ErrorCode, Is.EqualTo(ErrorCodes.Job.ProcessingFailed));
            WorkerJobAssertions.AssertPublicId(failedCompletion.FailureId);
        });
        Assert.Multiple(() =>
        {
            Assert.That(failure.Key, Is.EqualTo(new JobExecutionKey(EventId, TrashGroup)));
            Assert.That(failure.JobId, Is.EqualTo(slot.Require().JobId));
            Assert.That(failure.Attempt, Is.EqualTo(1));
            Assert.That(failure.FailureId, Is.EqualTo(failedCompletion.FailureId));
            Assert.That(failure.FailedAt, Is.EqualTo(Now));
            Assert.That(failure.ErrorCode, Is.EqualTo(ErrorCodes.Job.ProcessingFailed));
            Assert.That(failure.SourceMessageId, Is.EqualTo(DefaultMessageId));
        });
    }

    private static IEnumerable<TestCaseData> TransientFailureCases()
    {
        yield return new TestCaseData("result-fail-dependency", JobHoldReason.DependencyUnavailable)
            .SetName("Result.Fail containing DEPENDENCY_UNAVAILABLE");
        yield return new TestCaseData("failed-dependency", JobHoldReason.DependencyUnavailable)
            .SetName("Failed DEPENDENCY_UNAVAILABLE");
        yield return new TestCaseData("timeout-exception", JobHoldReason.Timeout)
            .SetName("TimeoutException");
        yield return new TestCaseData("timeout-cancellation", JobHoldReason.Timeout)
            .SetName("OperationCanceledException with timeout cause");
        yield return new TestCaseData("stopping-cancellation", JobHoldReason.Stopping)
            .SetName("Host cancellation during handler");
        yield return new TestCaseData("deferred", JobHoldReason.Deferred)
            .SetName("Deferred");
    }

    private static void EnqueueTransientFailure(
        WorkerJobTestHarness harness, RecordingJobHandler handler, string label, CancellationTokenSource cancellation)
    {
        switch (label)
        {
            case "result-fail-dependency":
                handler.EnqueueResult(Result.Fail<JobOutcome>(new IError[]
                {
                    new Error("Resource missing.").WithMetadata("ErrorCode", ErrorCodes.Common.ResourceNotFound),
                    new Error("Dependency down.").WithMetadata("ErrorCode", ErrorCodes.Common.DependencyUnavailable),
                }));
                break;
            case "failed-dependency":
                handler.EnqueueOutcome(new JobOutcome.Failed(ErrorCodes.Common.DependencyUnavailable));
                break;
            case "timeout-exception":
                handler.EnqueueException(new TimeoutException());
                break;
            case "timeout-cancellation":
                handler.EnqueueException(new OperationCanceledException("timed out", new TimeoutException()));
                break;
            case "stopping-cancellation":
                handler.Enqueue((_, _, token) =>
                {
                    cancellation.Cancel();
                    return Task.FromException<Result<JobOutcome>>(new OperationCanceledException(token));
                });
                break;
            case "deferred":
                handler.EnqueueOutcome(new JobOutcome.Deferred());
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(label));
        }
    }

    [TestCaseSource(nameof(TransientFailureCases))]
    [Property("CaseId", "WK-01-18")]
    public async Task ExecuteAsync_ShouldHoldTransientDeferredOrStoppingOutcomeWithoutFinalization(
        string label, JobHoldReason expectedReason)
    {
        var harness = new WorkerJobTestHarness();
        var slot = new AcquiredSlot();
        EnqueueLeasedStart(harness, slot);
        var handler = harness.RegisterTrashHandler();
        using var cancellation = new CancellationTokenSource();
        EnqueueTransientFailure(harness, handler, label, cancellation);

        var result = await harness.ExecuteWorkerJob.ExecuteAsync(DefaultTrashCommand(), cancellation.Token);

        WorkerJobAssertions.AssertHold(result, expectedReason);
        Assert.Multiple(() =>
        {
            Assert.That(harness.Heartbeat.CurrentRun, Is.Not.Null);
            Assert.That(harness.Heartbeat.CurrentRun!.StopCallCount, Is.EqualTo(1));
            Assert.That(harness.Heartbeat.CurrentRun.NewRenewalsStopped, Is.True);
            Assert.That(harness.Repository.ReadCalls, Has.Count.EqualTo(1));
            Assert.That(harness.Repository.FinishCalls, Is.Empty);
            Assert.That(harness.Repository.StageCalls, Is.Empty);
            Assert.That(harness.Repository.ConfirmCalls, Is.Empty);
            Assert.That(harness.UnitOfWork.SaveChangesCallCount, Is.Zero);
            Assert.That(handler.Calls, Has.Count.EqualTo(1));
        });
    }

    private static IEnumerable<TestCaseData> LeaseLossNotificationCases()
    {
        yield return new TestCaseData("lease-lost-succeeded", JobHoldReason.LeaseLost, false)
            .SetName("Lease lost then Succeeded");
        yield return new TestCaseData("lease-lost-failed", JobHoldReason.LeaseLost, false)
            .SetName("Lease lost then Failed");
        yield return new TestCaseData("lease-lost-canceled", JobHoldReason.LeaseLost, true)
            .SetName("Lease lost then cancellation");
        yield return new TestCaseData("renewal-failed", null, false)
            .SetName("Renewal failure notification");
    }

    [TestCaseSource(nameof(LeaseLossNotificationCases))]
    [Property("CaseId", "WK-01-19")]
    public async Task ExecuteAsync_ShouldHoldWithLeaseLossTakingPrecedenceOverHandlerOutcome(
        string label, JobHoldReason? expectedReason, bool throws)
    {
        var harness = new WorkerJobTestHarness();
        var slot = new AcquiredSlot();
        EnqueueLeasedStart(harness, slot);
        var handler = harness.RegisterTrashHandler();
        var tokenCancelled = false;
        handler.Enqueue((_, _, token) =>
        {
            if (label == "renewal-failed")
            {
                harness.Heartbeat.FailRenewal();
            }
            else
            {
                harness.Heartbeat.LoseLease();
            }

            tokenCancelled = token.IsCancellationRequested;
            if (throws)
            {
                return Task.FromException<Result<JobOutcome>>(new OperationCanceledException(token));
            }

            return Task.FromResult(Result.Ok<JobOutcome>(label == "lease-lost-failed"
                ? new JobOutcome.Failed(ErrorCodes.Common.ResourceNotFound)
                : new JobOutcome.Succeeded()));
        });

        var result = await harness.ExecuteWorkerJob.ExecuteAsync(DefaultTrashCommand());

        if (expectedReason is { } reason)
        {
            WorkerJobAssertions.AssertHold(result, reason);
        }
        else
        {
            WorkerJobAssertions.AssertHold(result);
        }

        Assert.Multiple(() =>
        {
            Assert.That(tokenCancelled, Is.True);
            Assert.That(harness.Heartbeat.CurrentRun, Is.Not.Null);
            Assert.That(harness.Heartbeat.CurrentRun!.StopCallCount, Is.EqualTo(1));
            Assert.That(harness.Repository.ReadCalls, Has.Count.EqualTo(1));
            Assert.That(harness.Repository.FinishCalls, Is.Empty);
            Assert.That(harness.Repository.StageCalls, Is.Empty);
            Assert.That(harness.Repository.ConfirmCalls, Is.Empty);
            Assert.That(harness.UnitOfWork.SaveChangesCallCount, Is.Zero);
            Assert.That(handler.Calls, Has.Count.EqualTo(1));
        });
    }

    private static IEnumerable<TestCaseData> FinalLeaseLostCases()
    {
        foreach (var outcome in new[] { "succeeded", "failed" })
        {
            foreach (var condition in new[] { "attempt-changed", "expired-boundary", "finish-null" })
            {
                yield return new TestCaseData(outcome, condition).SetName($"{outcome}, {condition}");
            }
        }
    }

    [TestCaseSource(nameof(FinalLeaseLostCases))]
    [Property("CaseId", "WK-01-20")]
    public async Task ExecuteAsync_ShouldHoldLeaseLostWhenFinalInspectionOrConditionalFinishFails(
        string outcome, string condition)
    {
        var harness = new WorkerJobTestHarness();
        var slot = new AcquiredSlot();
        EnqueueLeasedStart(harness, slot);
        var handler = harness.RegisterTrashHandler();
        var notice = new JobNotice(JobNoticeLevel.Information, "DONE");
        if (outcome == "succeeded")
        {
            handler.EnqueueOutcome(new JobOutcome.Succeeded(Notice: notice));
        }
        else
        {
            handler.EnqueueOutcome(new JobOutcome.Failed(ErrorCodes.Common.ResourceNotFound));
        }

        switch (condition)
        {
            case "attempt-changed":
                harness.Repository.EnqueueRead(() => Processing(
                    slot.Require().Delivery, slot.Require().JobId, 2, Now, Now, Now.Add(Lease)));
                break;
            case "expired-boundary":
                harness.Repository.EnqueueRead(() => Processing(
                    slot.Require().Delivery, slot.Require().JobId, 1,
                    Now.AddSeconds(-10), Now.AddSeconds(-10), Now));
                break;
            case "finish-null":
                harness.Repository.EnqueueRead(() => Processing(
                    slot.Require().Delivery, slot.Require().JobId, 1, Now, Now, Now.Add(Lease)));
                harness.Repository.EnqueueFinishNull();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(condition));
        }

        var result = await harness.ExecuteWorkerJob.ExecuteAsync(DefaultTrashCommand());

        WorkerJobAssertions.AssertHold(result, JobHoldReason.LeaseLost);
        Assert.That(harness.Heartbeat.CurrentRun, Is.Not.Null);
        Assert.That(harness.Heartbeat.CurrentRun!.StopCallCount, Is.EqualTo(1));
        Assert.That(harness.Repository.ReadCalls, Has.Count.EqualTo(2));
        if (condition == "finish-null")
        {
            Assert.That(harness.Repository.FinishCalls, Has.Count.EqualTo(1));
            var finish = harness.Repository.FinishCalls[0].Completion;
            if (outcome == "succeeded")
            {
                Assert.That(finish, Is.InstanceOf<JobCompletion.Succeeded>());
                Assert.That(((JobCompletion.Succeeded)finish).Lease, Is.EqualTo(slot.Require().Lease));
            }
            else
            {
                Assert.That(finish, Is.InstanceOf<JobCompletion.Failed>());
                Assert.That(((JobCompletion.Failed)finish).ErrorCode, Is.EqualTo(ErrorCodes.Common.ResourceNotFound));
            }
        }
        else
        {
            Assert.That(harness.Repository.FinishCalls, Is.Empty);
        }

        Assert.Multiple(() =>
        {
            Assert.That(harness.Repository.StageCalls, Is.Empty);
            Assert.That(harness.Repository.ConfirmCalls, Is.Empty);
            Assert.That(harness.UnitOfWork.SaveChangesCallCount, Is.Zero);
            Assert.That(handler.Calls, Has.Count.EqualTo(1));
        });
    }
}
