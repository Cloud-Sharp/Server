using CloudSharp.Core.Abstractions.Persistence.Workers;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Workers;
using CloudSharp.Core.UseCases.Workers.Dtos;
using CloudSharp.Core.UseCases.Workers.Executions;
using NUnit.Framework;
using static CloudSharp.Core.Tests.UseCases.Workers.WorkerJobTestData;

namespace CloudSharp.Core.Tests.UseCases.Workers;

public sealed partial class ExecuteWorkerJobUseCaseTests
{
    private static IEnumerable<TestCaseData> FinishedHistoryCases()
    {
        foreach (var group in new[] { TrashGroup, NotificationGroup })
        {
            yield return new TestCaseData(group, true).SetName($"{group} SUCCEEDED");
            yield return new TestCaseData(group, false).SetName($"{group} DEAD");
        }
    }

    [TestCaseSource(nameof(FinishedHistoryCases))]
    [Property("CaseId", "WK-01-07")]
    public async Task ExecuteAsync_ShouldAckAlreadyCompletedForFinishedHistory(string group, bool succeeded)
    {
        var harness = new WorkerJobTestHarness();
        var trash = group == TrashGroup;
        var delivery = trash
            ? Delivery(TrashGroup, OldMessageId, TrashConsumer, TrashEventType, 2)
            : NotificationDelivery(OldMessageId, NotificationConsumer, 2);
        var history = succeeded ? Succeeded(delivery) : Dead(delivery);
        if (trash)
        {
            harness.Repository.EnqueueRead(history);
        }
        else
        {
            harness.Repository.EnqueueLockRead(history);
        }

        var handler = trash
            ? harness.RegisterTrashHandler()
            : harness.RegisterNotificationHandler();
        var command = trash
            ? TrashCommand(EventId, TrashEventType, TrashRequested(EventId))
            : NotificationCommand(EventId, NotificationEventType, FileScanFailed(EventId));

        var result = await harness.ExecuteWorkerJob.ExecuteAsync(command);

        WorkerJobAssertions.AssertAck(result, JobAckReason.AlreadyCompleted);
        Assert.Multiple(() =>
        {
            Assert.That(harness.Repository.ReadCalls.Count, Is.EqualTo(trash ? 1 : 0));
            Assert.That(harness.Repository.LockReadCalls.Count, Is.EqualTo(trash ? 0 : 1));
            Assert.That(harness.Repository.StageCalls, Is.Empty);
            Assert.That(harness.Repository.AcquireCalls, Is.Empty);
            Assert.That(harness.Repository.FinishCalls, Is.Empty);
            Assert.That(harness.Repository.ConfirmCalls, Is.Empty);
            Assert.That(handler.Calls, Is.Empty);
            Assert.That(harness.Heartbeat.Starts, Is.Empty);
            Assert.That(harness.UnitOfWork.SaveChangesCallCount, Is.Zero);
        });
        var key = new JobExecutionKey(EventId, group);
        if (trash)
        {
            Assert.That(harness.Repository.ReadCalls[0].Key, Is.EqualTo(key));
        }
        else
        {
            Assert.That(harness.Repository.LockReadCalls[0].Key, Is.EqualTo(key));
        }
    }

    private static IEnumerable<TestCaseData> FailedHistoryCases()
    {
        yield return new TestCaseData(TrashGroup, 2).SetName("trash attempt 2");
        yield return new TestCaseData(NotificationGroup, 1).SetName("notification attempt 1");
    }

    [TestCaseSource(nameof(FailedHistoryCases))]
    [Property("CaseId", "WK-01-08")]
    public async Task ExecuteAsync_ShouldWriteSavedFailureForExistingFailedHistory(
        string group, int attempt)
    {
        var harness = new WorkerJobTestHarness();
        var trash = group == TrashGroup;
        var completedAt = Now.AddMinutes(-1);
        var delivery = trash
            ? Delivery(TrashGroup, OldMessageId, TrashConsumer, TrashEventType, 2)
            : NotificationDelivery(OldMessageId, NotificationConsumer, 2);
        var history = Failed(delivery, JobId, FailureId, attempt, completedAt, ErrorCodes.Common.ResourceNotFound);
        if (trash)
        {
            harness.Repository.EnqueueRead(history);
        }
        else
        {
            harness.Repository.EnqueueLockRead(history);
        }

        var handler = trash
            ? harness.RegisterTrashHandler()
            : harness.RegisterNotificationHandler();
        var command = trash
            ? TrashCommand(EventId, TrashEventType, TrashRequested(EventId))
            : NotificationCommand(EventId, NotificationEventType, FileScanFailed(EventId));

        var result = await harness.ExecuteWorkerJob.ExecuteAsync(command);

        var failure = WorkerJobAssertions.AssertDeadLetter(result);
        Assert.Multiple(() =>
        {
            Assert.That(failure.Key, Is.EqualTo(new JobExecutionKey(EventId, group)));
            Assert.That(failure.JobId, Is.EqualTo(JobId));
            Assert.That(failure.Attempt, Is.EqualTo(attempt));
            Assert.That(failure.FailureId, Is.EqualTo(FailureId));
            Assert.That(failure.FailedAt, Is.EqualTo(completedAt));
            Assert.That(failure.ErrorCode, Is.EqualTo(ErrorCodes.Common.ResourceNotFound));
            Assert.That(failure.SourceMessageId, Is.EqualTo(OldMessageId));
            Assert.That(harness.Repository.ReadCalls.Count, Is.EqualTo(trash ? 1 : 0));
            Assert.That(harness.Repository.LockReadCalls.Count, Is.EqualTo(trash ? 0 : 1));
            Assert.That(harness.Repository.StageCalls, Is.Empty);
            Assert.That(harness.Repository.AcquireCalls, Is.Empty);
            Assert.That(harness.Repository.FinishCalls, Is.Empty);
            Assert.That(handler.Calls, Is.Empty);
            Assert.That(harness.Heartbeat.Starts, Is.Empty);
            Assert.That(harness.UnitOfWork.SaveChangesCallCount, Is.Zero);
        });
    }

    [Test]
    [Property("CaseId", "WK-01-09")]
    public async Task ExecuteAsync_ShouldHoldLeaseActiveWhileDuplicateLeaseIsValid()
    {
        var harness = new WorkerJobTestHarness();
        var history = Processing(
            Delivery(TrashGroup, OldMessageId, TrashConsumer, TrashEventType, 2),
            jobId: JobId,
            attempt: 1,
            startedAt: Now.AddSeconds(-60),
            heartbeatAt: Now.AddSeconds(-60),
            leaseExpiresAt: Now.AddTicks(1));
        harness.Repository.EnqueueRead(history);
        var handler = harness.RegisterTrashHandler();

        var result = await harness.ExecuteWorkerJob.ExecuteAsync(DefaultTrashCommand());

        WorkerJobAssertions.AssertHold(result, JobHoldReason.LeaseActive);
        Assert.Multiple(() =>
        {
            Assert.That(harness.Repository.ReadCalls, Has.Count.EqualTo(1));
            Assert.That(harness.Repository.ReadCalls[0].Key, Is.EqualTo(new JobExecutionKey(EventId, TrashGroup)));
            Assert.That(harness.Repository.AcquireCalls, Is.Empty);
            Assert.That(harness.Repository.FinishCalls, Is.Empty);
            Assert.That(harness.Repository.StageCalls, Is.Empty);
            Assert.That(harness.Repository.ConfirmCalls, Is.Empty);
            Assert.That(harness.Heartbeat.Starts, Is.Empty);
            Assert.That(handler.Calls, Is.Empty);
            Assert.That(harness.UnitOfWork.SaveChangesCallCount, Is.Zero);
        });
    }
}
