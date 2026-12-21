using CloudSharp.Core.Abstractions.Persistence.Workers;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Workers;
using CloudSharp.Core.UseCases.Workers.DeadLetterConfirmations;
using CloudSharp.Core.UseCases.Workers.Dtos;
using FluentResults;
using NUnit.Framework;
using static CloudSharp.Core.Tests.UseCases.Workers.WorkerJobTestData;

namespace CloudSharp.Core.Tests.UseCases.Workers;

[TestFixture]
public sealed class ConfirmJobDeadLetterUseCaseTests
{
    private static readonly DateTimeOffset CompletedAt = Now.AddMinutes(-1);

    private static ConfirmJobDeadLetterCommand Command(
        JobExecutionKey? key = null,
        Guid? jobId = null,
        int attempt = 2,
        Guid? failureId = null,
        string dlqMessageId = DlqMessageId) =>
        new(key ?? new JobExecutionKey(EventId, TrashGroup), jobId ?? JobId, attempt,
            failureId ?? FailureId, dlqMessageId);

    private static JobDelivery HistoryDelivery() =>
        Delivery(TrashGroup, OldMessageId, TrashConsumer, TrashEventType, 2);

    private static WorkerJobExecution FailedHistory() =>
        Failed(HistoryDelivery(), JobId, FailureId, 2, CompletedAt, ErrorCodes.Common.ResourceNotFound);

    private static IEnumerable<TestCaseData> InvalidConfirmationCases()
    {
        var longValue = new string('x', 101);
        yield return new TestCaseData(
                new ConfirmJobDeadLetterCommand(
                    new JobExecutionKey(Guid.Empty, TrashGroup), JobId, 2, FailureId, DlqMessageId),
                "Key.SourceEventId")
            .SetName("empty source event id");
        yield return new TestCaseData(
                new ConfirmJobDeadLetterCommand(
                    new JobExecutionKey(V4Id, TrashGroup), JobId, 2, FailureId, DlqMessageId),
                "Key.SourceEventId")
            .SetName("uuid v4 source event id");
        foreach (var value in new[] { null, " ", longValue })
        {
            yield return new TestCaseData(
                    new ConfirmJobDeadLetterCommand(
                        new JobExecutionKey(EventId, value!), JobId, 2, FailureId, DlqMessageId),
                    "Key.ConsumerGroup")
                .SetName($"consumer group {value?.Length.ToString() ?? "null"}");
        }

        yield return new TestCaseData(Command(jobId: Guid.Empty), "JobId").SetName("empty job id");
        yield return new TestCaseData(Command(jobId: V4Id), "JobId").SetName("uuid v4 job id");
        yield return new TestCaseData(Command(attempt: 0), "Attempt").SetName("zero attempt");
        yield return new TestCaseData(Command(attempt: -1), "Attempt").SetName("negative attempt");
        yield return new TestCaseData(Command(failureId: Guid.Empty), "FailureId").SetName("empty failure id");
        yield return new TestCaseData(Command(failureId: V4Id), "FailureId").SetName("uuid v4 failure id");
        foreach (var value in new[] { null, " ", longValue })
        {
            yield return new TestCaseData(Command(dlqMessageId: value!), "DlqMessageId")
                .SetName($"dlq message id {value?.Length.ToString() ?? "null"}");
        }
    }

    [TestCaseSource(nameof(InvalidConfirmationCases))]
    [Property("CaseId", "WK-04-01")]
    public async Task ExecuteAsync_ShouldRejectInvalidConfirmationWithoutDependencies(
        ConfirmJobDeadLetterCommand command, string field)
    {
        var harness = new WorkerJobTestHarness();

        var result = await harness.ConfirmJobDeadLetter.ExecuteAsync(command);

        WorkerJobAssertions.AssertValidationFailure(result, field);
        harness.AssertNoDependencyCalls();
    }

    [Test]
    [Property("CaseId", "WK-04-02")]
    public async Task ExecuteAsync_ShouldConfirmMatchingFailedHistoryAndAckAfterCommit()
    {
        var harness = new WorkerJobTestHarness();
        harness.Repository.EnqueueRead(FailedHistory());
        harness.Repository.EnqueueConfirm(true);
        var command = Command();

        var result = await harness.ConfirmJobDeadLetter.ExecuteAsync(command);

        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value, Is.EqualTo(ConfirmJobDeadLetterResultDto.Ack));
        var confirm = harness.Repository.ConfirmCalls.Single();
        var expected = new JobDeadConfirmation(JobId, 2, FailureId, DlqMessageId);
        Assert.Multiple(() =>
        {
            Assert.That(confirm.Confirmation, Is.EqualTo(expected));
            Assert.That(confirm.TransactionId, Is.EqualTo(1));
            Assert.That(harness.Repository.ReadCalls, Has.Count.EqualTo(1));
            Assert.That(harness.Repository.ReadCalls[0].Key,
                Is.EqualTo(new JobExecutionKey(EventId, TrashGroup)));
            Assert.That(harness.Repository.LockReadCalls, Is.Empty);
            Assert.That(harness.Repository.StageCalls, Is.Empty);
            Assert.That(harness.Repository.AcquireCalls, Is.Empty);
            Assert.That(harness.Repository.FinishCalls, Is.Empty);
            Assert.That(harness.Repository.RenewCalls, Is.Empty);
            Assert.That(harness.Transactions.CommitCount, Is.EqualTo(1));
            Assert.That(harness.Transactions.RollbackCount, Is.Zero);
            Assert.That(harness.Transactions.TransactionCount, Is.EqualTo(1));
        });
        WorkerJobAssertions.AssertOrdered(harness.Log.Entries,
            "transaction.begin:1", "tx1:repo.confirm-dead", "transaction.commit:1");
    }

    [Test]
    [Property("CaseId", "WK-04-03")]
    public async Task ExecuteAsync_ShouldAckExistingDeadHistoryWithoutOverwritingReceipt()
    {
        var harness = new WorkerJobTestHarness();
        var dead = Dead(HistoryDelivery(), JobId, FailureId, 2, CompletedAt,
            ErrorCodes.Common.ResourceNotFound, ExistingDlqMessageId);
        harness.Repository.EnqueueRead(dead);

        var result = await harness.ConfirmJobDeadLetter.ExecuteAsync(Command(dlqMessageId: DlqMessageId));

        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value, Is.EqualTo(ConfirmJobDeadLetterResultDto.Ack));
        Assert.Multiple(() =>
        {
            Assert.That(harness.Repository.ReadCalls, Has.Count.EqualTo(1));
            Assert.That(harness.Repository.ConfirmCalls, Is.Empty);
            Assert.That(harness.Repository.LockReadCalls, Is.Empty);
            Assert.That(harness.Repository.StageCalls, Is.Empty);
            Assert.That(harness.Repository.AcquireCalls, Is.Empty);
            Assert.That(harness.Repository.FinishCalls, Is.Empty);
            Assert.That(harness.Repository.RenewCalls, Is.Empty);
            Assert.That(harness.Repository.LastReadExecution, Is.Not.Null);
            Assert.That(harness.Repository.LastReadExecution!.DlqMessageId,
                Is.EqualTo(ExistingDlqMessageId));
            Assert.That(harness.Repository.LastReadExecution.Status, Is.EqualTo(JobExecutionStatus.Dead));
        });
    }

    private static IEnumerable<TestCaseData> IncompatibleHistoryCases()
    {
        yield return new TestCaseData("no history", (WorkerJobExecution?)null);
        yield return new TestCaseData("failed job mismatch",
            Failed(HistoryDelivery(), OtherJobId, FailureId, 2, CompletedAt, ErrorCodes.Common.ResourceNotFound));
        yield return new TestCaseData("failed attempt mismatch",
            Failed(HistoryDelivery(), JobId, FailureId, 3, CompletedAt, ErrorCodes.Common.ResourceNotFound));
        yield return new TestCaseData("failed failure mismatch",
            Failed(HistoryDelivery(), JobId, OtherFailureId, 2, CompletedAt, ErrorCodes.Common.ResourceNotFound));
        yield return new TestCaseData("dead job mismatch",
            Dead(HistoryDelivery(), OtherJobId, FailureId, 2, CompletedAt, ErrorCodes.Common.ResourceNotFound));
        yield return new TestCaseData("dead attempt mismatch",
            Dead(HistoryDelivery(), JobId, FailureId, 3, CompletedAt, ErrorCodes.Common.ResourceNotFound));
        yield return new TestCaseData("dead failure mismatch",
            Dead(HistoryDelivery(), JobId, OtherFailureId, 2, CompletedAt, ErrorCodes.Common.ResourceNotFound));
        yield return new TestCaseData("succeeded same job and attempt",
            Succeeded(HistoryDelivery(), JobId, 2, CompletedAt));
        yield return new TestCaseData("processing same job and attempt",
            Processing(HistoryDelivery(), JobId, 2, heartbeatAt: Now, leaseExpiresAt: Now.Add(Lease)));
    }

    [TestCaseSource(nameof(IncompatibleHistoryCases))]
    [Property("CaseId", "WK-04-04")]
    public async Task ExecuteAsync_ShouldHoldWhenHistoryIsMissingMismatchedOrIncompatible(
        string label, WorkerJobExecution? history)
    {
        var harness = new WorkerJobTestHarness();
        harness.Repository.EnqueueRead(history);
        harness.Repository.EnqueueConfirm(true);

        var result = await harness.ConfirmJobDeadLetter.ExecuteAsync(Command());

        Assert.That(label, Is.Not.Null);
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value, Is.EqualTo(ConfirmJobDeadLetterResultDto.Hold));
        Assert.Multiple(() =>
        {
            Assert.That(harness.Repository.ReadCalls, Has.Count.EqualTo(1));
            Assert.That(harness.Repository.ConfirmCalls, Is.Empty);
            Assert.That(harness.Repository.LockReadCalls, Is.Empty);
            Assert.That(harness.Repository.StageCalls, Is.Empty);
            Assert.That(harness.Repository.AcquireCalls, Is.Empty);
            Assert.That(harness.Repository.FinishCalls, Is.Empty);
            Assert.That(harness.Repository.RenewCalls, Is.Empty);
        });
    }

    [Test]
    [Property("CaseId", "WK-04-05")]
    public async Task ExecuteAsync_ShouldAckDeadHistoryDiscoveredAfterZeroRowConditionalWrite()
    {
        var harness = new WorkerJobTestHarness();
        harness.Repository.EnqueueRead(FailedHistory());
        harness.Repository.EnqueueConfirm(false);
        var dead = Dead(HistoryDelivery(), JobId, FailureId, 2, CompletedAt,
            ErrorCodes.Common.ResourceNotFound, ExistingDlqMessageId);
        harness.Repository.EnqueueRead(dead);

        var result = await harness.ConfirmJobDeadLetter.ExecuteAsync(Command());

        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value, Is.EqualTo(ConfirmJobDeadLetterResultDto.Ack));
        var confirm = harness.Repository.ConfirmCalls.Single();
        Assert.Multiple(() =>
        {
            Assert.That(confirm.Confirmation,
                Is.EqualTo(new JobDeadConfirmation(JobId, 2, FailureId, DlqMessageId)));
            Assert.That(harness.Repository.ReadCalls, Has.Count.EqualTo(2));
            Assert.That(harness.Repository.ReadCalls.Select(call => call.Key),
                Is.All.EqualTo(new JobExecutionKey(EventId, TrashGroup)));
            Assert.That(harness.Repository.LastReadExecution, Is.Not.Null);
            Assert.That(harness.Repository.LastReadExecution!.DlqMessageId,
                Is.EqualTo(ExistingDlqMessageId));
            Assert.That(harness.Repository.ConfirmCalls, Has.Count.EqualTo(1));
        });
    }

    private static IEnumerable<TestCaseData> UnconfirmedRereadCases()
    {
        yield return new TestCaseData("no history", (WorkerJobExecution?)null);
        yield return new TestCaseData("different attempt",
            Failed(HistoryDelivery(), JobId, FailureId, 3, CompletedAt, ErrorCodes.Common.ResourceNotFound));
        yield return new TestCaseData("different failure",
            Failed(HistoryDelivery(), JobId, OtherFailureId, 2, CompletedAt, ErrorCodes.Common.ResourceNotFound));
        yield return new TestCaseData("still failed", FailedHistory());
    }

    [TestCaseSource(nameof(UnconfirmedRereadCases))]
    [Property("CaseId", "WK-04-06")]
    public async Task ExecuteAsync_ShouldHoldWhenRereadDoesNotConfirmSameFailure(
        string label, WorkerJobExecution? reread)
    {
        var harness = new WorkerJobTestHarness();
        harness.Repository.EnqueueRead(FailedHistory());
        harness.Repository.EnqueueConfirm(false);
        harness.Repository.EnqueueRead(reread);

        var result = await harness.ConfirmJobDeadLetter.ExecuteAsync(Command());

        Assert.That(label, Is.Not.Null);
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value, Is.EqualTo(ConfirmJobDeadLetterResultDto.Hold));
        Assert.Multiple(() =>
        {
            Assert.That(harness.Repository.ReadCalls, Has.Count.EqualTo(2));
            Assert.That(harness.Repository.ConfirmCalls, Has.Count.EqualTo(1));
        });
    }

    private static IEnumerable<TestCaseData> FailurePropagationCases()
    {
        yield return new TestCaseData("read-failure").SetName("RP-58 read failure");
        yield return new TestCaseData("confirm-failure").SetName("RP-63 failure");
        yield return new TestCaseData("commit-failure").SetName("Commit failure");
        yield return new TestCaseData("reread-failure").SetName("RP-58 reread failure");
    }

    [TestCaseSource(nameof(FailurePropagationCases))]
    [Property("CaseId", "WK-04-07")]
    public async Task ExecuteAsync_ShouldPropagateRepositoryAndCommitFailures(string label)
    {
        var harness = new WorkerJobTestHarness();
        var error = CommonError.DependencyUnavailable();
        switch (label)
        {
            case "read-failure":
                harness.Repository.EnqueueReadFailure(error);
                break;
            case "confirm-failure":
                harness.Repository.EnqueueRead(FailedHistory());
                harness.Repository.EnqueueConfirmFailure(error);
                break;
            case "commit-failure":
                harness.Repository.EnqueueRead(FailedHistory());
                harness.Repository.EnqueueConfirm(true);
                harness.Transactions.CommitFailureFactory = id => id == 1 ? error : null;
                break;
            case "reread-failure":
                harness.Repository.EnqueueRead(FailedHistory());
                harness.Repository.EnqueueConfirm(false);
                harness.Repository.EnqueueReadFailure(error);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(label));
        }

        var result = await harness.ConfirmJobDeadLetter.ExecuteAsync(Command());

        WorkerJobAssertions.AssertFailure(result, error);
        Assert.Multiple(() =>
        {
            Assert.That(harness.Repository.LockReadCalls, Is.Empty);
            Assert.That(harness.Repository.StageCalls, Is.Empty);
            Assert.That(harness.Repository.AcquireCalls, Is.Empty);
            Assert.That(harness.Repository.FinishCalls, Is.Empty);
            Assert.That(harness.Repository.RenewCalls, Is.Empty);
            Assert.That(harness.Transactions.CommitCount, Is.Zero);
        });
        switch (label)
        {
            case "read-failure":
                Assert.Multiple(() =>
                {
                    Assert.That(harness.Repository.ReadCalls, Has.Count.EqualTo(1));
                    Assert.That(harness.Repository.ConfirmCalls, Is.Empty);
                });
                break;
            case "confirm-failure":
                Assert.Multiple(() =>
                {
                    Assert.That(harness.Repository.ReadCalls, Has.Count.EqualTo(1));
                    Assert.That(harness.Repository.ConfirmCalls, Has.Count.EqualTo(1));
                    Assert.That(harness.Transactions.TransactionCount, Is.EqualTo(1));
                    Assert.That(harness.Transactions.RollbackCount, Is.EqualTo(1));
                });
                break;
            case "commit-failure":
                Assert.Multiple(() =>
                {
                    Assert.That(harness.Repository.ReadCalls, Has.Count.EqualTo(1));
                    Assert.That(harness.Repository.ConfirmCalls, Has.Count.EqualTo(1));
                    Assert.That(harness.Transactions.TransactionCount, Is.EqualTo(1));
                    Assert.That(harness.Transactions.CommitFailureCount, Is.EqualTo(1));
                    Assert.That(harness.Transactions.RollbackCount, Is.Zero);
                });
                break;
            case "reread-failure":
                Assert.Multiple(() =>
                {
                    Assert.That(harness.Repository.ReadCalls, Has.Count.EqualTo(2));
                    Assert.That(harness.Repository.ConfirmCalls, Has.Count.EqualTo(1));
                    Assert.That(harness.Transactions.CommitFailureCount, Is.Zero);
                });
                break;
        }
    }
}
