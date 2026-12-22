using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Workers;
using CloudSharp.Core.Tests.UseCases.Workers;
using CloudSharp.Core.Workers;
using NUnit.Framework;
using static CloudSharp.Core.Tests.UseCases.Workers.WorkerJobTestData;

namespace CloudSharp.Core.Tests.Workers;

public sealed partial class WorkerJobPipelineTests
{
    private static IEnumerable<TestCaseData> LeasedFailureCases()
    {
        yield return new TestCaseData("read-failure");
        yield return new TestCaseData("acquire-failure");
        yield return new TestCaseData("final-read-failure");
        yield return new TestCaseData("finish-failure");
        yield return new TestCaseData("acquire-commit-failure");
        yield return new TestCaseData("finalize-commit-failure");
    }

    [TestCaseSource(nameof(LeasedFailureCases))]
    [Property("CaseId", "WK-01-26")]
    public async Task ExecuteAsync_ShouldPropagateLeasedPersistenceFailures(string label)
    {
        var harness = new WorkerJobTestHarness();
        var error = CommonError.DependencyUnavailable();
        var handler = harness.RegisterTrashHandler();
        var slot = new AcquiredSlot();
        switch (label)
        {
            case "read-failure":
                harness.Repository.EnqueueReadFailure(error);
                break;
            case "acquire-failure":
                harness.Repository.EnqueueRead();
                harness.Repository.EnqueueAcquireFailure(error);
                break;
            case "final-read-failure":
                EnqueueLeasedStart(harness, slot);
                harness.Repository.EnqueueReadFailure(error);
                break;
            case "finish-failure":
                EnqueueLeasedStart(harness, slot);
                harness.Repository.EnqueueRead(() => slot.Require());
                harness.Repository.EnqueueFinishFailure(error);
                break;
            case "acquire-commit-failure":
                EnqueueLeasedStart(harness, slot);
                harness.Transactions.CommitFailureFactory = id => id == 1 ? error : null;
                break;
            case "finalize-commit-failure":
                EnqueueLeasedStart(harness, slot);
                harness.Repository.EnqueueRead(() => slot.Require());
                harness.Repository.EnqueueFinish(completion =>
                    SucceededFrom(completion, slot.Require().Delivery, Now, slot.Require().JobId));
                harness.Transactions.CommitFailureFactory = id => id == 2 ? error : null;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(label));
        }

        var result = await harness.Pipeline.ExecuteAsync(DefaultTrashMessage());

        WorkerJobAssertions.AssertFailure(result, error);
        Assert.Multiple(() =>
        {
            Assert.That(harness.Repository.StageCalls, Is.Empty);
            Assert.That(harness.Repository.ConfirmCalls, Is.Empty);
            Assert.That(harness.UnitOfWork.SaveChangesCallCount, Is.Zero);
            Assert.That(harness.Repository.ReadCalls.Count, Is.EqualTo(label is "read-failure" or "acquire-failure" or "acquire-commit-failure" ? 1 : 2));
            Assert.That(harness.Repository.AcquireCalls.Count, Is.EqualTo(label == "read-failure" ? 0 : 1));
            Assert.That(harness.Repository.FinishCalls.Count, Is.EqualTo(label is "finish-failure" or "finalize-commit-failure" ? 1 : 0));
            Assert.That(harness.Heartbeat.Starts.Count, Is.EqualTo(label is "read-failure" or "acquire-failure" or "acquire-commit-failure" ? 0 : 1));
            Assert.That(handler.Calls.Count, Is.EqualTo(label is "read-failure" or "acquire-failure" or "acquire-commit-failure" ? 0 : 1));
        });
        if (label is "final-read-failure" or "finish-failure" or "finalize-commit-failure")
        {
            Assert.That(harness.Heartbeat.CurrentRun!.StopCallCount, Is.EqualTo(1));
        }
        else
        {
            Assert.That(harness.Log.Entries, Has.None.EndsWith("handler.supported-versions"));
        }

        if (label == "acquire-commit-failure")
        {
            Assert.Multiple(() =>
            {
                Assert.That(harness.Transactions.CommitFailureCount, Is.EqualTo(1));
                Assert.That(harness.Transactions.CommitCount, Is.Zero);
            });
        }
        else if (label == "finalize-commit-failure")
        {
            Assert.Multiple(() =>
            {
                Assert.That(harness.Transactions.CommitCount, Is.EqualTo(1));
                Assert.That(harness.Transactions.CommitFailureCount, Is.EqualTo(1));
            });
        }
    }

    private static IEnumerable<TestCaseData> NotificationFailurePropagationCases()
    {
        yield return new TestCaseData("lock-read-failure");
        yield return new TestCaseData("stage-failure");
        yield return new TestCaseData("save-failure");
        yield return new TestCaseData("commit-failure");
    }

    [TestCaseSource(nameof(NotificationFailurePropagationCases))]
    [Property("CaseId", "WK-01-26")]
    public async Task ExecuteAsync_ShouldPropagateNotificationPersistenceFailures(string label)
    {
        var harness = new WorkerJobTestHarness();
        var error = CommonError.DependencyUnavailable();
        var handler = harness.RegisterNotificationHandler();
        switch (label)
        {
            case "lock-read-failure":
                harness.Repository.EnqueueLockReadFailure(error);
                break;
            case "stage-failure":
                harness.Repository.EnqueueLockRead();
                harness.Repository.EnqueueStageFailure(error);
                break;
            case "save-failure":
                harness.Repository.EnqueueLockRead();
                harness.UnitOfWork.SaveFailures.Enqueue(error);
                break;
            case "commit-failure":
                harness.Repository.EnqueueLockRead();
                harness.Transactions.CommitFailureFactory = id => id == 1 ? error : null;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(label));
        }

        var result = await harness.Pipeline.ExecuteAsync(DefaultNotificationMessage());

        WorkerJobAssertions.AssertFailure(result, error);
        Assert.Multiple(() =>
        {
            Assert.That(harness.Repository.LockReadCalls, Has.Count.EqualTo(1));
            Assert.That(handler.Calls.Count, Is.EqualTo(label == "lock-read-failure" ? 0 : 1));
            Assert.That(harness.Repository.StageCalls.Count, Is.EqualTo(label == "lock-read-failure" ? 0 : 1));
            Assert.That(harness.UnitOfWork.SaveChangesCallCount, Is.EqualTo(label is "save-failure" or "commit-failure" ? 1 : 0));
            Assert.That(harness.Repository.StageCalls.Where(
                call => call.Execution.Status == JobExecutionStatus.Failed), Is.Empty);
            Assert.That(harness.Transactions.TransactionCount, Is.EqualTo(1));
            Assert.That(harness.Transactions.CommitCount, Is.Zero);
            Assert.That(harness.Transactions.CommitFailureCount, Is.EqualTo(label == "commit-failure" ? 1 : 0));
            Assert.That(harness.Repository.ReadCalls, Is.Empty);
            Assert.That(harness.Repository.AcquireCalls, Is.Empty);
            Assert.That(harness.Repository.FinishCalls, Is.Empty);
            Assert.That(harness.Heartbeat.Starts, Is.Empty);
        });
    }
}
