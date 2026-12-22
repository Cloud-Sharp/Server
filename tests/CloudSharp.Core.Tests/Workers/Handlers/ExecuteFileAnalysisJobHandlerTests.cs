using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.Tests.UseCases.Workers;
using CloudSharp.Core.UseCases.FileAnalyses.Dtos;
using CloudSharp.Core.UseCases.FileAnalyses.Execution;
using CloudSharp.Core.Workers;
using CloudSharp.Core.Workers.Handlers;
using FluentResults;
using NUnit.Framework;
using static CloudSharp.Core.Tests.UseCases.Workers.WorkerJobTestData;

namespace CloudSharp.Core.Tests.Workers.Handlers;

[TestFixture]
public sealed class ExecuteFileAnalysisJobHandlerTests
{
    [TestCase(MalwareScanGroup, "MALWARE_SCAN", FileAnalysisType.MalwareScan)]
    [TestCase(MetadataGroup, "METADATA", FileAnalysisType.Metadata)]
    [TestCase(MetadataGroup, "THUMBNAIL", FileAnalysisType.Thumbnail)]
    [Property("CaseId", "FA-02-JOB-01")]
    public async Task HandleAsync_ShouldPassTheMessageTypeAndTheSameJobOnTakeover(
        string group, string name, FileAnalysisType expected)
    {
        var completed = Executed(FileAnalysisStatus.Completed);
        var execution = new RecordingUseCase<ExecuteFileAnalysisCommand, ExecuteFileAnalysisResultDto>(completed, completed);
        var handler = new ExecuteFileAnalysisJobHandler(group, execution);
        var message = FileAnalysisPlanned(analysisType: name);

        await handler.HandleAsync(Context(group, attempt: 1), message);
        await handler.HandleAsync(Context(group, attempt: 2), message);

        Assert.That(handler.ConsumerGroup, Is.EqualTo(group));
        Assert.That(execution.Calls.Select(call => call.Input), Is.All.EqualTo(
            new ExecuteFileAnalysisCommand(message.Payload.AnalysisPublicId!.Value, JobId, expected)));
    }

    private static IEnumerable<TestCaseData> OutcomesWithoutNotice()
    {
        yield return new TestCaseData(Executed(null)).SetName("Execution is missing");
        yield return new TestCaseData(Executed(FileAnalysisStatus.Completed)).SetName("Completed");
        yield return new TestCaseData(Executed(FileAnalysisStatus.Partial, ErrorCodes.FileAnalysis.ScanIncomplete))
            .SetName("Partial");
        yield return new TestCaseData(Executed(FileAnalysisStatus.Processing)).SetName("Another job owns the execution");
        yield return new TestCaseData(Executed(FileAnalysisStatus.Failed, ErrorCodes.FileAnalysis.Timeout))
            .SetName("Failed before this delivery");
        yield return new TestCaseData(Failed(ErrorCodes.FileAnalysis.TargetUnavailable)).SetName("Target is being purged");
        yield return new TestCaseData(Failed(ErrorCodes.FileAnalysis.ScanDisabled)).SetName("Scan was disabled");
    }

    [TestCaseSource(nameof(OutcomesWithoutNotice))]
    [Property("CaseId", "FA-02-JOB-02")]
    public async Task HandleAsync_ShouldSucceedWithoutNotice(Result<ExecuteFileAnalysisResultDto> executed)
    {
        var result = await HandleAsync(executed);

        Assert.That(result.Value, Is.EqualTo(new JobOutcome.Succeeded()));
    }

    private static IEnumerable<TestCaseData> StoredFailures()
    {
        yield return new TestCaseData(Failed(ErrorCodes.FileAnalysis.Timeout, retryScheduled: true),
            new JobNotice(JobNoticeLevel.Warning, ErrorCodes.FileAnalysis.Timeout)).SetName("Retry was scheduled");
        foreach (var cause in new[] { ErrorCodes.FileAnalysis.ProviderFailed, ErrorCodes.FileAnalysis.Timeout })
        {
            yield return new TestCaseData(Failed(cause),
                    new JobNotice(JobNoticeLevel.Error, ErrorCodes.FileAnalysis.RetryExhausted, cause))
                .SetName($"Retries were exhausted by {cause}");
        }
        yield return new TestCaseData(Failed(ErrorCodes.FileAnalysis.SchemaInvalid),
            new JobNotice(JobNoticeLevel.Error, ErrorCodes.FileAnalysis.SchemaInvalid)).SetName("Result schema is invalid");
        yield return new TestCaseData(Failed(ErrorCodes.File.StorageMissing),
            new JobNotice(JobNoticeLevel.Error, ErrorCodes.File.StorageMissing)).SetName("Stored object is missing");
        yield return new TestCaseData(Failed(ErrorCodes.FileAnalysis.Unsupported),
            new JobNotice(JobNoticeLevel.Information, ErrorCodes.FileAnalysis.Unsupported)).SetName("Content is unsupported");
    }

    [TestCaseSource(nameof(StoredFailures))]
    [Property("CaseId", "FA-02-JOB-03")]
    public async Task HandleAsync_ShouldSucceedWithNoticeForStoredFailure(
        Result<ExecuteFileAnalysisResultDto> executed, JobNotice expected)
    {
        var result = await HandleAsync(executed);

        Assert.That(((JobOutcome.Succeeded)result.Value).Notice, Is.EqualTo(expected));
    }

    [TestCase(ErrorCodes.Job.SchemaUnsupported)]
    [TestCase(ErrorCodes.Common.PreconditionFailed)]
    [Property("CaseId", "FA-02-JOB-04")]
    public async Task HandleAsync_ShouldQuarantineWithTheUseCaseCode(string code)
    {
        var result = await HandleAsync(Result.Fail<ExecuteFileAnalysisResultDto>(new JobError(code, "execution failed")));

        Assert.That(JobFailurePolicy.Classify(result, JobMode.Leased), Is.EqualTo(new JobFailureClassification.Failed(code)));
    }

    private static Task<Result<JobOutcome>> HandleAsync(Result<ExecuteFileAnalysisResultDto> executed) =>
        new ExecuteFileAnalysisJobHandler(MetadataGroup,
                new RecordingUseCase<ExecuteFileAnalysisCommand, ExecuteFileAnalysisResultDto>(executed))
            .HandleAsync(Context(MetadataGroup), FileAnalysisPlanned(analysisType: "METADATA"));

    private static Result<ExecuteFileAnalysisResultDto> Executed(FileAnalysisStatus? status, string? errorCode = null) =>
        Result.Ok(new ExecuteFileAnalysisResultDto(status, errorCode, false, null));

    private static Result<ExecuteFileAnalysisResultDto> Failed(string code, bool retryScheduled = false) =>
        Result.Ok(new ExecuteFileAnalysisResultDto(FileAnalysisStatus.Failed, code, retryScheduled, code));

    private static JobContext Context(string group, int attempt = 1) => new(JobId, attempt, group, $"{group}-w1", EventId);
}
