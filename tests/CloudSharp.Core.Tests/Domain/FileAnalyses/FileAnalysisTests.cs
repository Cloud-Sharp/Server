using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.FileAnalyses;
using FluentResults;
using NUnit.Framework;

namespace CloudSharp.Core.Tests.Domain.FileAnalyses;

public sealed class FileAnalysisTests
{
    private const string MetadataResult = """{"magikaGroup":"document","previewKind":"PDF"}""";
    private static readonly DateTimeOffset PlannedAt = new(2026, 12, 8, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset StartedAt = PlannedAt.AddMinutes(1);
    private static readonly DateTimeOffset FinishedAt = StartedAt.AddMinutes(1);
    private static readonly Guid JobId = Guid.Parse("01977b63-0773-78cb-bc18-9bb4a1fc4001");

    [Test]
    public void Create_ShouldPlanPendingExecution()
    {
        var result = FileAnalysis.Create(1, 2, 3, FileAnalysisType.Metadata, 1, PlannedAt);

        Assert.That(result.IsSuccess, Is.True);
        var analysis = result.Value;
        Assert.That(analysis.PublicId.Version, Is.EqualTo(7));
        Assert.That(analysis.Status, Is.EqualTo(FileAnalysisStatus.Pending));
        Assert.That(analysis.ExecutionSequence, Is.EqualTo(1));
        Assert.That(analysis.Attempt, Is.Zero);
        Assert.That(analysis.CreatedAt, Is.EqualTo(PlannedAt));
    }

    [TestCase(0)]
    [TestCase(2)]
    public void Create_ShouldRejectUnsupportedSchemaVersion(int schemaVersion)
    {
        var result = FileAnalysis.Create(1, 2, 3, FileAnalysisType.Metadata, schemaVersion, PlannedAt);

        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors[0].Metadata[CloudSharpError.ErrorCodeMetadataKey], Is.EqualTo(ErrorCodes.FileAnalysis.SchemaInvalid));
    }

    [Test]
    public void Start_ShouldRecordJobAndAttempt()
    {
        var analysis = Plan(FileAnalysisType.Metadata);

        var result = analysis.Start(JobId, StartedAt);

        Assert.That(result.IsSuccess, Is.True);
        Assert.That(analysis.Status, Is.EqualTo(FileAnalysisStatus.Processing));
        Assert.That(analysis.JobId, Is.EqualTo(JobId));
        Assert.That(analysis.Attempt, Is.EqualTo(1));
        Assert.That(analysis.StartedAt, Is.EqualTo(StartedAt));
    }

    [Test]
    public void Start_ShouldRejectDuplicateClaim()
    {
        var analysis = Start(FileAnalysisType.Metadata);

        var result = analysis.Start(JobId, FinishedAt);

        AssertError(result, ErrorCodes.FileAnalysis.InvalidState);
        Assert.That(analysis.Attempt, Is.EqualTo(1));
        Assert.That(analysis.StartedAt, Is.EqualTo(StartedAt));
    }

    [TestCase(FileAnalysisType.MalwareScan, """{"verdict":"PASSED"}""")]
    [TestCase(FileAnalysisType.MalwareScan, """{"verdict":"MALICIOUS"}""")]
    [TestCase(FileAnalysisType.Metadata, MetadataResult)]
    [TestCase(FileAnalysisType.Metadata, """{"magikaGroup":"unknown","previewKind":null}""")]
    [TestCase(FileAnalysisType.Thumbnail, """{"storageObjectKey":"thumbnails/result.png"}""")]
    public void Complete_ShouldStoreValidatedResult(FileAnalysisType analysisType, string json)
    {
        var analysis = Start(analysisType);

        var result = analysis.Complete(json, FinishedAt);

        Assert.That(result.IsSuccess, Is.True);
        Assert.That(analysis.Status, Is.EqualTo(FileAnalysisStatus.Completed));
        Assert.That(analysis.ResultJson, Is.EqualTo(json));
        Assert.That(analysis.ErrorCode, Is.Null);
        Assert.That(analysis.CompletedAt, Is.EqualTo(FinishedAt));
    }

    [TestCase(FileAnalysisType.Metadata, null)]
    [TestCase(FileAnalysisType.Metadata, "{")]
    [TestCase(FileAnalysisType.Metadata, "[]")]
    [TestCase(FileAnalysisType.Metadata, """{"previewKind":"PDF"}""")]
    [TestCase(FileAnalysisType.Metadata, """{"magikaGroup":"document","previewKind":5}""")]
    [TestCase(FileAnalysisType.Metadata, """{"magikaGroup":"\ud800"}""")]
    [TestCase(FileAnalysisType.Metadata, """{"magikaGroup":"document","magikaGroup":"image"}""")]
    [TestCase(FileAnalysisType.MalwareScan, """{"verdict":"FAILED"}""")]
    [TestCase(FileAnalysisType.Thumbnail, MetadataResult)]
    public void Complete_ShouldLeaveExecutionUnchanged(FileAnalysisType analysisType, string? json)
    {
        var analysis = Start(analysisType);

        var result = analysis.Complete(json, FinishedAt);

        AssertError(result, ErrorCodes.FileAnalysis.SchemaInvalid);
        Assert.That(analysis.Status, Is.EqualTo(FileAnalysisStatus.Processing));
        Assert.That(analysis.ResultJson, Is.Null);
        Assert.That(analysis.CompletedAt, Is.Null);
    }

    [Test]
    public void Complete_ShouldRejectInvalidUtf16()
    {
        var analysis = Start(FileAnalysisType.Metadata);
        const string json = "{\"magikaGroup\":\"\uD800\"}";

        var result = analysis.Complete(json, FinishedAt);

        AssertError(result, ErrorCodes.FileAnalysis.SchemaInvalid);
    }

    [Test]
    public void CompletePartial_ShouldRequireWarningCode()
    {
        var analysis = Start(FileAnalysisType.Metadata);

        var result = analysis.CompletePartial(MetadataResult, " ", FinishedAt);

        AssertError(result, ErrorCodes.FileAnalysis.InvalidState);
        Assert.That(analysis.Status, Is.EqualTo(FileAnalysisStatus.Processing));
        Assert.That(analysis.ResultJson, Is.Null);
    }

    [TestCase(FileAnalysisStatus.Failed, null)]
    [TestCase(FileAnalysisStatus.Partial, MetadataResult)]
    public void ScheduleRetry_ShouldPreserveExecutionHistory(FileAnalysisStatus finalStatus, string? json)
    {
        const string warningOrError = "ANALYSIS_PROVIDER_FAILED";
        var analysis = Start(FileAnalysisType.Metadata);
        var finish = finalStatus == FileAnalysisStatus.Failed
            ? analysis.Fail(warningOrError, FinishedAt)
            : analysis.CompletePartial(json, warningOrError, FinishedAt);
        Assert.That(finish.IsSuccess, Is.True);

        var result = analysis.ScheduleRetry(FinishedAt);

        Assert.That(result.IsSuccess, Is.True);
        var retry = result.Value;
        Assert.That(retry.Status, Is.EqualTo(FileAnalysisStatus.Pending));
        Assert.That(retry.PublicId, Is.Not.EqualTo(analysis.PublicId));
        Assert.That(retry.ExecutionSequence, Is.EqualTo(analysis.ExecutionSequence + 1));
        Assert.That(retry.Attempt, Is.EqualTo(analysis.Attempt));
        Assert.That(retry.JobId, Is.Null);
        Assert.That(retry.ResultJson, Is.Null);
        Assert.That(retry.ErrorCode, Is.Null);
        Assert.That(retry.StartedAt, Is.Null);
        Assert.That(retry.CompletedAt, Is.Null);
        Assert.That(analysis.Status, Is.EqualTo(finalStatus));
        Assert.That(analysis.ResultJson, Is.EqualTo(json));
        Assert.That(analysis.ErrorCode, Is.EqualTo(warningOrError));
        Assert.That(analysis.CompletedAt, Is.EqualTo(FinishedAt));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void CancelMalwareScan_ShouldRecordTerminalCancellation(bool inProgress)
    {
        var analysis = inProgress ? Start(FileAnalysisType.MalwareScan) : Plan(FileAnalysisType.MalwareScan);

        var result = analysis.CancelMalwareScan(StartedAt, FinishedAt);

        Assert.That(result.IsSuccess, Is.True);
        Assert.That(analysis.Status, Is.EqualTo(FileAnalysisStatus.Failed));
        Assert.That(analysis.ErrorCode, Is.EqualTo(ErrorCodes.FileAnalysis.ScanDisabled));
        Assert.That(analysis.CompletedAt, Is.EqualTo(FinishedAt));
        Assert.That(analysis.ScheduleRetry(FinishedAt).IsFailed, Is.True);
        AssertError(analysis.Complete("""{"verdict":"PASSED"}""", FinishedAt), ErrorCodes.FileAnalysis.InvalidState);
    }

    [Test]
    public void CancelMalwareScan_ShouldPreserveExecutionAtCutoff()
    {
        var analysis = Plan(FileAnalysisType.MalwareScan);

        var result = analysis.CancelMalwareScan(PlannedAt, FinishedAt);

        AssertError(result, ErrorCodes.FileAnalysis.InvalidState);
        Assert.That(analysis.Status, Is.EqualTo(FileAnalysisStatus.Pending));
    }

    [Test]
    public void Reconstitute_ShouldPreserveStoredResultAndExecutionDetails()
    {
        var publicId = Guid.Parse("01977b63-0773-78cb-bc18-9bb4a1fc4002");

        var analysis = FileAnalysis.Reconstitute(
            4, publicId, 1, 2, 3, FileAnalysisType.Metadata, FileAnalysisStatus.Completed, 1,
            "magika", "v1", 2, null, "{}", null, 0, PlannedAt, null, FinishedAt);

        Assert.That(analysis.Id, Is.EqualTo(4));
        Assert.That(analysis.PublicId, Is.EqualTo(publicId));
        Assert.That(analysis.Status, Is.EqualTo(FileAnalysisStatus.Completed));
        Assert.That(analysis.ExecutionSequence, Is.EqualTo(2));
        Assert.That(analysis.Provider, Is.EqualTo("magika"));
        Assert.That(analysis.ModelVersion, Is.EqualTo("v1"));
        Assert.That(analysis.ResultJson, Is.EqualTo("{}"));
        Assert.That(analysis.StartedAt, Is.Null);
        Assert.That(analysis.CompletedAt, Is.EqualTo(FinishedAt));
    }

    private static FileAnalysis Plan(FileAnalysisType analysisType) =>
        FileAnalysis.Create(1, 2, 3, analysisType, 1, PlannedAt).Value;

    private static FileAnalysis Start(FileAnalysisType analysisType)
    {
        var analysis = Plan(analysisType);
        Assert.That(analysis.Start(JobId, StartedAt).IsSuccess, Is.True);
        return analysis;
    }

    private static void AssertError(Result result, string errorCode)
    {
        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors[0].Metadata[CloudSharpError.ErrorCodeMetadataKey], Is.EqualTo(errorCode));
    }
}
