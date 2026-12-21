using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence.Workers;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Workers;
using CloudSharp.Core.Messaging;
using CloudSharp.Core.UseCases.Workers.Dtos;
using CloudSharp.Core.UseCases.Workers.Executions;
using FluentResults;
using NUnit.Framework;
using static CloudSharp.Core.Tests.UseCases.Workers.WorkerJobTestData;

namespace CloudSharp.Core.Tests.UseCases.Workers;

public sealed partial class ExecuteWorkerJobUseCaseTests
{
    [Test]
    [Property("CaseId", "WK-01-10")]
    public async Task ExecuteAsync_ShouldAcquireThenStartHeartbeatAndCallHandler()
    {
        var harness = new WorkerJobTestHarness();
        var slot = new AcquiredSlot();
        EnqueueLeasedStart(harness, slot);
        harness.Repository.EnqueueRead(() => slot.Require());
        harness.Repository.EnqueueFinish(completion =>
            SucceededFrom(completion, slot.Require().Delivery, Now, slot.Require().JobId));
        var handler = harness.RegisterTrashHandler();
        var command = DefaultTrashCommand();

        var result = await harness.ExecuteWorkerJob.ExecuteAsync(command);

        WorkerJobAssertions.AssertAck(result, JobAckReason.Succeeded);
        var start = harness.Repository.AcquireCalls.Single().Claim as JobClaim.Start;
        Assert.That(start, Is.Not.Null);
        var startClaim = start!;
        Assert.Multiple(() =>
        {
            Assert.That(startClaim.Delivery.Key, Is.EqualTo(new JobExecutionKey(EventId, TrashGroup)));
            Assert.That(startClaim.Delivery.SourceMessageId, Is.EqualTo(DefaultMessageId));
            Assert.That(startClaim.Delivery.ConsumerName, Is.EqualTo(TrashConsumer));
            Assert.That(startClaim.Delivery.JobType, Is.EqualTo(TrashEventType));
            Assert.That(startClaim.Delivery.JobVersion, Is.EqualTo(2));
            Assert.That(startClaim.Duration, Is.EqualTo(Lease));
            WorkerJobAssertions.AssertPublicId(startClaim.JobId);
        });
        var jobId = slot.Require().JobId;
        Assert.That(jobId, Is.EqualTo(startClaim.JobId));
        Assert.That(harness.Heartbeat.Starts, Has.Count.EqualTo(1));
        Assert.That(harness.Heartbeat.Starts[0].Lease, Is.EqualTo(new JobLease(jobId, 1, Lease)));
        Assert.That(harness.Heartbeat.Starts[0].TransactionId, Is.Zero);
        var call = handler.Calls.Single();
        Assert.Multiple(() =>
        {
            Assert.That(call.Context.JobId, Is.EqualTo(jobId));
            Assert.That(call.Context.Attempt, Is.EqualTo(1));
            Assert.That(call.Context.ConsumerGroup, Is.EqualTo(TrashGroup));
            Assert.That(call.Context.ConsumerName, Is.EqualTo(TrashConsumer));
            Assert.That(call.Context.SourceEventId, Is.EqualTo(EventId));
            Assert.That(call.Context.LeaseOwner, Is.EqualTo($"{jobId:N}:1"));
            Assert.That(call.Message, Is.EqualTo(command.Message));
        });
        Assert.That(harness.Handlers.Lookups, Has.Count.EqualTo(1));
        WorkerJobAssertions.AssertOrdered(harness.Log.Entries,
            "transaction.begin:1", "tx1:repo.read", "tx1:handlers.find", "tx1:repo.acquire.start",
            "transaction.commit:1", "handler.supported-versions", "heartbeat.start", "handler.handle");
        var finish = harness.Repository.FinishCalls.Single().Completion as JobCompletion.Succeeded;
        Assert.That(finish, Is.Not.Null);
        Assert.That(finish!.Lease, Is.EqualTo(new JobLease(jobId, 1, Lease)));
    }

    [TestCase(0)]
    [TestCase(-1)]
    [Property("CaseId", "WK-01-11")]
    public async Task ExecuteAsync_ShouldTakeOverExpiredLeaseAndCallHandlerWithNewAttempt(int expiryOffsetSeconds)
    {
        var harness = new WorkerJobTestHarness();
        var expiry = Now.AddSeconds(expiryOffsetSeconds);
        var history = Processing(
            Delivery(TrashGroup, OldMessageId, TrashConsumer, TrashEventType, 2),
            jobId: JobId,
            attempt: 2,
            startedAt: expiry.AddSeconds(-60),
            heartbeatAt: expiry.AddSeconds(-30),
            leaseExpiresAt: expiry);
        harness.Repository.EnqueueRead(history);
        var slot = new AcquiredSlot();
        EnqueueClaimResponse(harness, slot);
        var handler = harness.RegisterTrashHandler();
        handler.EnqueueOutcome(new JobOutcome.Deferred());
        var command = TrashCommand(
            EventId, TrashEventType, TrashRequested(EventId),
            consumerName: "trash-w2", sourceMessageId: NewMessageId);

        var result = await harness.ExecuteWorkerJob.ExecuteAsync(command);

        WorkerJobAssertions.AssertHold(result, JobHoldReason.Deferred);
        var takeOver = harness.Repository.AcquireCalls.Single().Claim as JobClaim.TakeOver;
        Assert.That(takeOver, Is.Not.Null);
        var claim = takeOver!;
        Assert.Multiple(() =>
        {
            Assert.That(claim.JobId, Is.EqualTo(JobId));
            Assert.That(claim.ExpectedAttempt, Is.EqualTo(2));
            Assert.That(claim.ExpectedLeaseExpiresAt, Is.EqualTo(expiry));
            Assert.That(claim.Duration, Is.EqualTo(Lease));
            Assert.That(claim.Delivery.Key, Is.EqualTo(new JobExecutionKey(EventId, TrashGroup)));
            Assert.That(claim.Delivery.ConsumerName, Is.EqualTo("trash-w2"));
            Assert.That(claim.Delivery.SourceMessageId, Is.EqualTo(NewMessageId));
            Assert.That(claim.Delivery.JobType, Is.EqualTo(TrashEventType));
            Assert.That(claim.Delivery.JobVersion, Is.EqualTo(2));
        });
        Assert.That(harness.Heartbeat.Starts.Single().Lease, Is.EqualTo(new JobLease(JobId, 3, Lease)));
        var call = handler.Calls.Single();
        Assert.Multiple(() =>
        {
            Assert.That(call.Context.JobId, Is.EqualTo(JobId));
            Assert.That(call.Context.Attempt, Is.EqualTo(3));
            Assert.That(call.Context.ConsumerGroup, Is.EqualTo(TrashGroup));
            Assert.That(call.Context.ConsumerName, Is.EqualTo("trash-w2"));
            Assert.That(call.Context.SourceEventId, Is.EqualTo(EventId));
            Assert.That(call.Context.LeaseOwner, Is.EqualTo($"{JobId:N}:3"));
            Assert.That(call.Message, Is.EqualTo(command.Message));
        });
        Assert.That(harness.Handlers.Lookups, Has.Count.EqualTo(1));
        WorkerJobAssertions.AssertOrdered(harness.Log.Entries,
            "transaction.begin:1", "tx1:repo.read", "tx1:handlers.find", "tx1:repo.acquire.take-over",
            "transaction.commit:1", "handler.supported-versions", "heartbeat.start", "handler.handle");
        Assert.Multiple(() =>
        {
            Assert.That(harness.Repository.ReadCalls, Has.Count.EqualTo(1));
            Assert.That(harness.Repository.FinishCalls, Is.Empty);
            Assert.That(harness.Repository.StageCalls, Is.Empty);
        });
    }

    private static async Task<(WorkerJobTestHarness Harness, Result<ExecuteWorkerJobResultDto> Result)>
        ExecuteContentionAsync(string initialKind, string secondKind)
    {
        var harness = new WorkerJobTestHarness();
        var delivery = Delivery(TrashGroup, OldMessageId, TrashConsumer, TrashEventType, 2);
        if (initialKind == "expired")
        {
            harness.Repository.EnqueueRead(Processing(
                delivery, JobId, 1, Now.AddSeconds(-60), Now.AddSeconds(-60), Now));
        }
        else
        {
            harness.Repository.EnqueueRead();
        }

        harness.Repository.EnqueueAcquireNull();
        switch (secondKind)
        {
            case "succeeded":
                harness.Repository.EnqueueRead(Succeeded(delivery));
                break;
            case "dead":
                harness.Repository.EnqueueRead(Dead(delivery));
                break;
            case "failed":
                harness.Repository.EnqueueRead(Failed(
                    delivery, JobId, FailureId, 1, Now.AddMinutes(-1), ErrorCodes.Common.ResourceNotFound));
                break;
            case "valid":
                harness.Repository.EnqueueRead(Processing(
                    delivery, JobId, 1, Now, Now, Now.Add(Lease)));
                break;
            case "none":
                harness.Repository.EnqueueRead();
                break;
            case "expired":
                harness.Repository.EnqueueRead(Processing(
                    delivery, JobId, 1, Now.AddSeconds(-60), Now.AddSeconds(-60), Now));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(secondKind));
        }

        harness.RegisterTrashHandler();
        var result = await harness.ExecuteWorkerJob.ExecuteAsync(DefaultTrashCommand());
        return (harness, result);
    }

    private static void AssertContentionDependencies(WorkerJobTestHarness harness, string initialKind)
    {
        Assert.That(harness.Repository.ReadCalls, Has.Count.EqualTo(2));
        Assert.That(harness.Repository.ReadCalls.Select(call => call.Key),
            Is.All.EqualTo(new JobExecutionKey(EventId, TrashGroup)));
        Assert.That(harness.Repository.AcquireCalls, Has.Count.EqualTo(1));
        if (initialKind == "expired")
        {
            var takeOver = harness.Repository.AcquireCalls[0].Claim as JobClaim.TakeOver;
            Assert.That(takeOver, Is.Not.Null);
            Assert.Multiple(() =>
            {
                Assert.That(takeOver!.JobId, Is.EqualTo(JobId));
                Assert.That(takeOver.ExpectedAttempt, Is.EqualTo(1));
                Assert.That(takeOver.ExpectedLeaseExpiresAt, Is.EqualTo(Now));
            });
        }
        else
        {
            Assert.That(harness.Repository.AcquireCalls[0].Claim, Is.InstanceOf<JobClaim.Start>());
        }

        Assert.Multiple(() =>
        {
            Assert.That(harness.Handlers.Lookups, Has.Count.EqualTo(1));
            Assert.That(harness.Log.Entries, Has.None.EndsWith("handler.supported-versions"));
            Assert.That(harness.Log.Entries, Has.None.EndsWith("handler.handle"));
            Assert.That(harness.Heartbeat.Starts, Is.Empty);
            Assert.That(harness.Repository.FinishCalls, Is.Empty);
            Assert.That(harness.Repository.StageCalls, Is.Empty);
            Assert.That(harness.Repository.ConfirmCalls, Is.Empty);
            Assert.That(harness.UnitOfWork.SaveChangesCallCount, Is.Zero);
        });
    }

    private static IEnumerable<TestCaseData> ContentionFinishedCases()
    {
        foreach (var initial in new[] { "absent", "expired" })
        {
            foreach (var second in new[] { "succeeded", "dead" })
            {
                yield return new TestCaseData(initial, second).SetName($"initial {initial}, reread {second}");
            }
        }
    }

    [TestCaseSource(nameof(ContentionFinishedCases))]
    [Property("CaseId", "WK-01-12")]
    public async Task ExecuteAsync_ShouldAckAlreadyCompletedAfterAcquisitionContention(
        string initialKind, string secondKind)
    {
        var (harness, result) = await ExecuteContentionAsync(initialKind, secondKind);

        WorkerJobAssertions.AssertAck(result, JobAckReason.AlreadyCompleted);
        AssertContentionDependencies(harness, initialKind);
    }

    [TestCase("absent")]
    [TestCase("expired")]
    [Property("CaseId", "WK-01-12")]
    public async Task ExecuteAsync_ShouldWriteSavedFailureAfterAcquisitionContention(string initialKind)
    {
        var (harness, result) = await ExecuteContentionAsync(initialKind, "failed");

        var failure = WorkerJobAssertions.AssertDeadLetter(result);
        Assert.Multiple(() =>
        {
            Assert.That(failure.Key, Is.EqualTo(new JobExecutionKey(EventId, TrashGroup)));
            Assert.That(failure.JobId, Is.EqualTo(JobId));
            Assert.That(failure.Attempt, Is.EqualTo(1));
            Assert.That(failure.FailureId, Is.EqualTo(FailureId));
            Assert.That(failure.FailedAt, Is.EqualTo(Now.AddMinutes(-1)));
            Assert.That(failure.ErrorCode, Is.EqualTo(ErrorCodes.Common.ResourceNotFound));
            Assert.That(failure.SourceMessageId, Is.EqualTo(OldMessageId));
        });
        AssertContentionDependencies(harness, initialKind);
    }

    [TestCase("absent")]
    [TestCase("expired")]
    [Property("CaseId", "WK-01-12")]
    public async Task ExecuteAsync_ShouldHoldLeaseActiveAfterAcquisitionContention(string initialKind)
    {
        var (harness, result) = await ExecuteContentionAsync(initialKind, "valid");

        WorkerJobAssertions.AssertHold(result, JobHoldReason.LeaseActive);
        AssertContentionDependencies(harness, initialKind);
    }

    [TestCase("absent")]
    [TestCase("expired")]
    [Property("CaseId", "WK-01-12")]
    public async Task ExecuteAsync_ShouldHoldContentionWhenHistoryRemainsAcquirable(string initialKind)
    {
        foreach (var secondKind in new[] { "none", "expired" })
        {
            var (harness, result) = await ExecuteContentionAsync(initialKind, secondKind);

            WorkerJobAssertions.AssertHold(result, JobHoldReason.Contention);
            AssertContentionDependencies(harness, initialKind);
        }
    }

    private static IEnumerable<TestCaseData> MissingHandlerBodyCases()
    {
        yield return new TestCaseData((StreamEvent?)null).SetName("null body");
        yield return new TestCaseData(TrashRequested(EventId)).SetName("valid body");
    }

    [TestCaseSource(nameof(MissingHandlerBodyCases))]
    [Property("CaseId", "WK-01-13")]
    public async Task ExecuteAsync_ShouldQuarantineMissingHandlerWithHandlerNotFound(StreamEvent? message)
    {
        var harness = new WorkerJobTestHarness();
        var slot = new AcquiredSlot();
        EnqueueLeasedStart(harness, slot);
        harness.Repository.EnqueueRead(() => slot.Require());
        harness.Repository.EnqueueFinish(completion =>
            FailedFrom(completion, slot.Require().Delivery, Now, slot.Require().JobId));
        var command = TrashCommand(EventId, TrashEventType, message);

        var result = await harness.ExecuteWorkerJob.ExecuteAsync(command);

        var start = harness.Repository.AcquireCalls.Single().Claim as JobClaim.Start;
        Assert.That(start, Is.Not.Null);
        var startClaim = start!;
        Assert.Multiple(() =>
        {
            Assert.That(startClaim.Delivery.Key, Is.EqualTo(new JobExecutionKey(EventId, TrashGroup)));
            Assert.That(startClaim.Delivery.JobType, Is.EqualTo(TrashEventType));
            Assert.That(startClaim.Delivery.JobVersion, Is.EqualTo(1));
            Assert.That(startClaim.Duration, Is.EqualTo(Lease));
            WorkerJobAssertions.AssertPublicId(startClaim.JobId);
        });
        Assert.That(harness.Handlers.Lookups, Has.Count.EqualTo(1));
        Assert.That(harness.Handlers.Lookups[0].ConsumerGroup, Is.EqualTo(TrashGroup));
        Assert.That(harness.Handlers.Lookups[0].EventType, Is.EqualTo(TrashEventType));
        var finish = harness.Repository.FinishCalls.Single();
        var failed = finish.Completion as JobCompletion.Failed;
        Assert.That(failed, Is.Not.Null);
        var failedCompletion = failed!;
        Assert.Multiple(() =>
        {
            Assert.That(failedCompletion.ErrorCode, Is.EqualTo(ErrorCodes.Job.HandlerNotFound));
            Assert.That(failedCompletion.Lease, Is.EqualTo(slot.Require().Lease));
            WorkerJobAssertions.AssertPublicId(failedCompletion.FailureId);
        });
        var failure = WorkerJobAssertions.AssertDeadLetter(result);
        Assert.Multiple(() =>
        {
            Assert.That(failure.Key, Is.EqualTo(new JobExecutionKey(EventId, TrashGroup)));
            Assert.That(failure.JobId, Is.EqualTo(slot.Require().JobId));
            Assert.That(failure.Attempt, Is.EqualTo(1));
            Assert.That(failure.FailureId, Is.EqualTo(failedCompletion.FailureId));
            Assert.That(failure.FailedAt, Is.EqualTo(Now));
            Assert.That(failure.ErrorCode, Is.EqualTo(ErrorCodes.Job.HandlerNotFound));
            Assert.That(failure.SourceMessageId, Is.EqualTo(DefaultMessageId));
        });
        AssertLeasedContractFailureOrder(harness);
    }

    private static IEnumerable<TestCaseData> ContractViolationCases()
    {
        yield return new TestCaseData((StreamEvent?)null).SetName("null body");
        yield return new TestCaseData(TrashRequested(EventId) with { EventVersion = 2 }).SetName("unsupported version");
        yield return new TestCaseData(TrashRequested(EventId) with { AggregatePublicId = null })
            .SetName("missing aggregate public id");
        yield return new TestCaseData(TrashRequested(EventId) with { EventType = NotificationEventType })
            .SetName("mismatched event type");
        yield return new TestCaseData(TrashRequested(PublicId(88))).SetName("mismatched event id");
    }

    [TestCaseSource(nameof(ContractViolationCases))]
    [Property("CaseId", "WK-01-14")]
    public async Task ExecuteAsync_ShouldQuarantineContractViolationWithSchemaUnsupported(StreamEvent? message)
    {
        var harness = new WorkerJobTestHarness();
        var slot = new AcquiredSlot();
        EnqueueLeasedStart(harness, slot);
        harness.Repository.EnqueueRead(() => slot.Require());
        harness.Repository.EnqueueFinish(completion =>
            FailedFrom(completion, slot.Require().Delivery, Now, slot.Require().JobId));
        var handler = harness.RegisterTrashHandler();
        var command = TrashCommand(EventId, TrashEventType, message);

        var result = await harness.ExecuteWorkerJob.ExecuteAsync(command);

        var start = harness.Repository.AcquireCalls.Single().Claim as JobClaim.Start;
        Assert.That(start, Is.Not.Null);
        var startClaim = start!;
        Assert.Multiple(() =>
        {
            Assert.That(startClaim.Delivery.Key, Is.EqualTo(new JobExecutionKey(EventId, TrashGroup)));
            Assert.That(startClaim.Delivery.JobType, Is.EqualTo(TrashEventType));
            Assert.That(startClaim.Delivery.JobVersion, Is.EqualTo(2));
            Assert.That(startClaim.Duration, Is.EqualTo(Lease));
            WorkerJobAssertions.AssertPublicId(startClaim.JobId);
        });
        Assert.That(handler.Calls, Is.Empty);
        Assert.That(harness.Handlers.Lookups, Has.Count.EqualTo(1));
        var finish = harness.Repository.FinishCalls.Single();
        var failed = finish.Completion as JobCompletion.Failed;
        Assert.That(failed, Is.Not.Null);
        var failedCompletion = failed!;
        Assert.Multiple(() =>
        {
            Assert.That(failedCompletion.ErrorCode, Is.EqualTo(ErrorCodes.Job.SchemaUnsupported));
            Assert.That(failedCompletion.Lease, Is.EqualTo(slot.Require().Lease));
            WorkerJobAssertions.AssertPublicId(failedCompletion.FailureId);
        });
        var failure = WorkerJobAssertions.AssertDeadLetter(result);
        Assert.Multiple(() =>
        {
            Assert.That(failure.Key, Is.EqualTo(new JobExecutionKey(EventId, TrashGroup)));
            Assert.That(failure.JobId, Is.EqualTo(slot.Require().JobId));
            Assert.That(failure.Attempt, Is.EqualTo(1));
            Assert.That(failure.FailureId, Is.EqualTo(failedCompletion.FailureId));
            Assert.That(failure.FailedAt, Is.EqualTo(Now));
            Assert.That(failure.ErrorCode, Is.EqualTo(ErrorCodes.Job.SchemaUnsupported));
            Assert.That(failure.SourceMessageId, Is.EqualTo(DefaultMessageId));
        });
        AssertLeasedContractFailureOrder(harness);
    }

    private static void AssertLeasedContractFailureOrder(WorkerJobTestHarness harness)
    {
        Assert.That(harness.Heartbeat.Starts, Is.Empty);
        Assert.That(harness.Log.Entries, Does.Not.Contain("tx1:handler.supported-versions"));
        WorkerJobAssertions.AssertOrdered(harness.Log.Entries,
            "tx1:repo.read", "tx1:handlers.find", "tx1:repo.acquire.start", "transaction.commit:1",
            "tx2:repo.read", "tx2:repo.finish", "transaction.commit:2");
    }
}
