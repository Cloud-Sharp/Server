using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.TrashOperations;
using CloudSharp.Core.Tests.UseCases.Workers;
using CloudSharp.Core.UseCases.Trash.Dtos;
using CloudSharp.Core.UseCases.Trash.Processing;
using CloudSharp.Core.Workers;
using CloudSharp.Core.Workers.Handlers;
using FluentResults;
using NUnit.Framework;
using static CloudSharp.Core.Tests.UseCases.Workers.WorkerJobTestData;

namespace CloudSharp.Core.Tests.Workers.Handlers;

[TestFixture]
public sealed class ProcessTrashOperationJobHandlerTests
{
    [Test]
    [Property("CaseId", "TR-06-JOB-01")]
    public async Task HandleAsync_ShouldClaimWithADifferentOwnerForEachAttempt()
    {
        var completed = Processed(TrashOperationStatus.Completed);
        var processing = new RecordingUseCase<ProcessTrashOperationCommand, ProcessTrashOperationResultDto>(completed, completed);
        var handler = new ProcessTrashOperationJobHandler(processing);
        var message = TrashRequested();
        using var lease = new CancellationTokenSource();

        await handler.HandleAsync(Context(attempt: 1), message, lease.Token);
        await handler.HandleAsync(Context(attempt: 2), message, lease.Token);

        Assert.That(processing.Calls.Select(call => call.Input), Is.EqualTo(new[]
        {
            new ProcessTrashOperationCommand(message.AggregatePublicId!.Value, $"{JobId:N}:1"),
            new ProcessTrashOperationCommand(message.AggregatePublicId!.Value, $"{JobId:N}:2"),
        }));
        Assert.That(processing.Calls.Select(call => call.Token), Is.All.EqualTo(lease.Token));
    }

    [TestCase(TrashOperationStatus.Completed, "COMPLETED")]
    [TestCase(TrashOperationStatus.Pending, "PENDING")]
    [TestCase(TrashOperationStatus.Failed, "FAILED")]
    [Property("CaseId", "TR-06-JOB-02")]
    public async Task HandleAsync_ShouldSucceedWithoutNoticeWhenThisCallRecordedNoFailure(
        TrashOperationStatus status, string stored)
    {
        var result = await HandleAsync(Processed(status));

        Assert.That(result.Value, Is.EqualTo(new JobOutcome.Succeeded($$"""{"status":"{{stored}}"}""")));
    }

    private static IEnumerable<TestCaseData> StoredFailures()
    {
        yield return new TestCaseData(ErrorCodes.Trash.StorageDeleteFailed, ErrorCodes.Trash.StorageDeleteFailed,
            new JobNotice(JobNoticeLevel.Warning, ErrorCodes.Trash.StorageDeleteFailed)).SetName("Retryable failure");
        yield return new TestCaseData(ErrorCodes.Trash.RetryExhausted, ErrorCodes.Trash.StorageDeleteFailed,
            new JobNotice(JobNoticeLevel.Error, ErrorCodes.Trash.RetryExhausted, ErrorCodes.Trash.StorageDeleteFailed))
            .SetName("Exhausted failure keeps its cause");
    }

    [TestCaseSource(nameof(StoredFailures))]
    [Property("CaseId", "TR-06-JOB-03")]
    public async Task HandleAsync_ShouldSucceedWithNoticeForStoredFailure(
        string lastErrorCode, string failureCode, JobNotice expected)
    {
        var result = await HandleAsync(Processed(TrashOperationStatus.Failed, lastErrorCode, failureCode));

        Assert.That(((JobOutcome.Succeeded)result.Value).Notice, Is.EqualTo(expected));
    }

    [Test]
    [Property("CaseId", "TR-06-JOB-04")]
    public async Task HandleAsync_ShouldDeferWhileAnotherOwnerHoldsTheOperation()
    {
        var result = await HandleAsync(Processed(TrashOperationStatus.Processing));

        Assert.That(result.Value, Is.TypeOf<JobOutcome.Deferred>());
    }

    [Test]
    [Property("CaseId", "TR-06-JOB-05")]
    public async Task HandleAsync_ShouldQuarantineMissingOperation()
    {
        var error = CommonError.ResourceNotFound();

        var result = await HandleAsync(Result.Fail<ProcessTrashOperationResultDto>(error));

        WorkerJobAssertions.AssertFailure(result, error);
        Assert.That(JobFailurePolicy.Classify(result, JobMode.Leased),
            Is.EqualTo(new JobFailureClassification.Failed(ErrorCodes.Common.ResourceNotFound)));
    }

    private static Task<Result<JobOutcome>> HandleAsync(Result<ProcessTrashOperationResultDto> processed) =>
        new ProcessTrashOperationJobHandler(
                new RecordingUseCase<ProcessTrashOperationCommand, ProcessTrashOperationResultDto>(processed))
            .HandleAsync(Context(), TrashRequested());

    private static Result<ProcessTrashOperationResultDto> Processed(
        TrashOperationStatus status, string? lastErrorCode = null, string? failureCode = null) =>
        Result.Ok(new ProcessTrashOperationResultDto(status, lastErrorCode, failureCode));

    private static JobContext Context(int attempt = 1) => new(JobId, attempt, TrashGroup, TrashConsumer, EventId);
}
