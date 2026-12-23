using System.Text.Json;
using CloudSharp.Core.Abstractions.Observability;
using CloudSharp.Core.Abstractions.Persistence.FileAnalyses;
using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Processing;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.Domain.Tags;
using CloudSharp.Core.UseCases.FileAnalyses.Dtos;
using CloudSharp.Core.UseCases.FileAnalyses.Execution;
using FluentResults;
using NUnit.Framework;
using ContentFile = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Core.Tests.UseCases.FileAnalyses;

public sealed class ExecuteFileAnalysisUseCaseTests
{
    [TestCase(TestName = "FA-02-NULL ExecuteAsync_ShouldThrowArgumentNullException")]
    public void ExecuteAsync_ShouldThrowArgumentNullException()
    {
        var harness = new FileAnalysisTestHarness();

        Assert.ThrowsAsync<ArgumentNullException>(async () => await harness.Execute.ExecuteAsync(null!));

        harness.AssertNoDependencyCalls();
    }

    [TestCaseSource(nameof(InvalidCommands))]
    public async Task ExecuteAsync_ShouldReturnContentInvalidReference(
        ExecuteFileAnalysisCommand command,
        string propertyName)
    {
        var harness = new FileAnalysisTestHarness();

        var result = await harness.Execute.ExecuteAsync(command);

        FileAnalysisTestData.Failure(result, ErrorCodes.Content.InvalidReference, propertyName);
        harness.AssertNoDependencyCalls();
    }

    [TestCase(0, TestName = "FA-02-01 ExecuteAsync_ShouldRejectUndefinedAnalysisType_0")]
    [TestCase(4, TestName = "FA-02-01 ExecuteAsync_ShouldRejectUndefinedAnalysisType_4")]
    public async Task ExecuteAsync_ShouldRejectUndefinedAnalysisType(int analysisType)
    {
        var harness = new FileAnalysisTestHarness();
        var command = new ExecuteFileAnalysisCommand(
            PublicId(600_999), FileAnalysisTestData.JobId, (FileAnalysisType)analysisType);

        var result = await harness.Execute.ExecuteAsync(command);

        FileAnalysisTestData.Failure(
            result, ErrorCodes.Job.SchemaUnsupported, nameof(ExecuteFileAnalysisCommand.AnalysisType));
        harness.AssertNoDependencyCalls();
    }

    [TestCase(FileAnalysisStatus.Pending, TestName = "FA-02-38 ExecuteAsync_ShouldRejectMismatchedTypeOfPendingAnalysis")]
    [TestCase(FileAnalysisStatus.Processing, TestName = "FA-02-38 ExecuteAsync_ShouldRejectMismatchedTypeOfOwnedAnalysis")]
    [TestCase(FileAnalysisStatus.Completed, TestName = "FA-02-38 ExecuteAsync_ShouldRejectMismatchedTypeOfFinishedAnalysis")]
    public async Task ExecuteAsync_ShouldRejectMismatchedAnalysisTypeWithoutClaimingOrProcessing(FileAnalysisStatus status)
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File();
        var analysis = FileAnalysisTestData.Analysis(
            file: file, type: FileAnalysisType.MalwareScan, status: status, jobId: FileAnalysisTestData.JobId);
        harness.Seed(analysis, file);

        var result = await harness.Execute.ExecuteAsync(
            Command(analysis) with { AnalysisType = FileAnalysisType.Metadata });

        FileAnalysisTestData.Failure(result, ErrorCodes.Job.SchemaUnsupported);
        Assert.That(harness.Calls, Has.Count.EqualTo(1), "Only the stored execution is read.");
        AssertProcessingCalls(harness, 0);
        harness.AssertNoWrites();
        Assert.That(harness.Transaction.TransactionIds, Is.Empty);
    }

    [TestCase(TestName = "FA-02-02 ExecuteAsync_ShouldReturnEmptyResultForMissingAnalysis")]
    public async Task ExecuteAsync_ShouldReturnEmptyResultForMissingAnalysis()
    {
        var harness = new FileAnalysisTestHarness();
        var command = new ExecuteFileAnalysisCommand(
            PublicId(600_999), FileAnalysisTestData.JobId, FileAnalysisType.Metadata);

        var result = await harness.Execute.ExecuteAsync(command);

        var dto = FileAnalysisTestData.Success(result);
        Assert.That(dto.Status, Is.Null);
        Assert.That(dto.ErrorCode, Is.Null);
        Assert.That(dto.RetryScheduled, Is.False);
        Assert.That(dto.OriginalErrorCode, Is.Null);
        Assert.That(harness.AnalysisReads, Is.EqualTo(new[] { ((long?)null, command.AnalysisPublicId) }));
        Assert.That(harness.FileReads, Is.Empty);
        AssertProcessingCalls(harness, 0);
        harness.AssertNoWrites();
        Assert.That(harness.Transaction.TransactionIds, Is.Empty);
    }

    [TestCaseSource(nameof(AlreadyHandledCases))]
    public async Task ExecuteAsync_ShouldReturnStoredOutcomeWithoutProcessing(
        FileAnalysisStatus status,
        bool differentJob)
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File();
        var assignedJob = differentJob ? PublicId(800_999) : FileAnalysisTestData.JobId;
        var analysis = FileAnalysisTestData.Analysis(
            file: file, status: status, jobId: assignedJob, attempt: 2);
        harness.Seed(analysis, file);

        var result = await harness.Execute.ExecuteAsync(Command(analysis));

        var dto = FileAnalysisTestData.Success(result);
        Assert.That(dto.Status, Is.EqualTo(status));
        Assert.That(dto.ErrorCode, Is.EqualTo(analysis.ErrorCode));
        Assert.That(dto.RetryScheduled, Is.False);
        Assert.That(dto.OriginalErrorCode, Is.Null);
        Assert.That(harness.AnalysisAdds, Is.Empty);
        Assert.That(harness.AnalysisUpdates, Is.Empty);
        Assert.That(harness.FileUpdates, Is.Empty);
        Assert.That(harness.OutcomeEvents, Is.Empty);
        Assert.That(harness.Saves, Is.Empty);
        AssertProcessingCalls(harness, 0);
    }

    [TestCase(TestName = "FA-02-04 ExecuteAsync_ShouldClaimProcessAndApplyPassedMalwareScan")]
    public async Task ExecuteAsync_ShouldClaimProcessAndApplyPassedMalwareScan()
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File(version: 4);
        var analysis = Pending(FileAnalysisType.MalwareScan, file);
        harness.Seed(analysis, file);
        harness.MalwareResults.Enqueue(Result.Ok(new MalwareScanResult(MalwareScanVerdict.Passed)));

        var result = await harness.Execute.ExecuteAsync(Command(analysis));

        var dto = FileAnalysisTestData.Success(result);
        Assert.That(harness.AnalysisUpdates, Has.Count.EqualTo(2));
        var claim = harness.AnalysisUpdates[0];
        Assert.That(claim.ExpectedStatus, Is.EqualTo(FileAnalysisStatus.Pending));
        Assert.That(claim.ExpectedJobId, Is.Null);
        Assert.That(claim.Analysis.Status, Is.EqualTo(FileAnalysisStatus.Processing));
        Assert.That(claim.Analysis.JobId, Is.EqualTo(FileAnalysisTestData.JobId));
        Assert.That(claim.Analysis.Attempt, Is.EqualTo(1));
        Assert.That(claim.Analysis.StartedAt, Is.EqualTo(FileAnalysisTestData.Now));
        Assert.That(harness.Transaction.CommittedTransactionIds, Does.Contain(claim.TransactionId));
        var scan = harness.ScanCalls.Single();
        Assert.That(scan.Source.StorageProvider, Is.EqualTo(file.StorageProvider));
        Assert.That(scan.Source.StorageObjectKey, Is.EqualTo(file.StorageObjectKey));
        Assert.That(scan.Timeout, Is.EqualTo(harness.Settings.Executors[FileAnalysisType.MalwareScan].Timeout));
        Assert.That(harness.Calls.IndexOf("processor.scan"),
            Is.GreaterThan(harness.Calls.IndexOf("transaction.commit")));
        var completion = harness.AnalysisUpdates[1];
        Assert.That(completion.ExpectedStatus, Is.EqualTo(FileAnalysisStatus.Processing));
        Assert.That(completion.ExpectedJobId, Is.EqualTo(FileAnalysisTestData.JobId));
        Assert.That(completion.Analysis.Status, Is.EqualTo(FileAnalysisStatus.Completed));
        Assert.That(completion.Analysis.ResultJson, Is.EqualTo("{\"verdict\":\"PASSED\"}"));
        var fileUpdate = harness.FileUpdates.Single();
        Assert.That(fileUpdate.ExpectedVersion, Is.EqualTo(4));
        Assert.That(fileUpdate.File.ScanStatus, Is.EqualTo(FileScanStatus.Passed));
        Assert.That(fileUpdate.File.Version, Is.EqualTo(5));
        Assert.That(fileUpdate.File.UpdatedAt, Is.EqualTo(FileAnalysisTestData.Now));
        Assert.That(fileUpdate.TransactionId, Is.EqualTo(completion.TransactionId));
        var outcome = harness.OutcomeEvents.Single();
        Assert.That(outcome.Status, Is.EqualTo(FileAnalysisStatus.Completed));
        Assert.That(outcome.ErrorCode, Is.Null);
        Assert.That(outcome.TransactionId, Is.EqualTo(completion.TransactionId));
        var scanEvent = harness.ScanEvents.Single();
        Assert.That(scanEvent.FilePublicId, Is.EqualTo(file.PublicId));
        Assert.That(scanEvent.Status, Is.EqualTo(FileScanStatus.Passed));
        Assert.That(scanEvent.TransactionId, Is.EqualTo(completion.TransactionId));
        Assert.That(harness.Transaction.CommitCount, Is.EqualTo(2));
        Assert.That(dto.Status, Is.EqualTo(FileAnalysisStatus.Completed));
        Assert.That(dto.ErrorCode, Is.Null);
        Assert.That(dto.RetryScheduled, Is.False);
        Assert.That(dto.OriginalErrorCode, Is.Null);
    }

    [TestCase(TestName = "FA-02-05 ExecuteAsync_ShouldResumeSameJobWithoutClaimingAgain")]
    public async Task ExecuteAsync_ShouldResumeSameJobWithoutClaimingAgain()
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File();
        var startedAt = FileAnalysisTestData.Now.AddMinutes(-1);
        var analysis = Processing(FileAnalysisType.MalwareScan, file, attempt: 2, startedAt: startedAt);
        harness.Seed(analysis, file);
        harness.MalwareResults.Enqueue(Result.Ok(new MalwareScanResult(MalwareScanVerdict.Passed)));

        var result = await harness.Execute.ExecuteAsync(Command(analysis));

        FileAnalysisTestData.Success(result);
        var completion = harness.AnalysisUpdates.Single();
        Assert.That(completion.Analysis.Status, Is.EqualTo(FileAnalysisStatus.Completed));
        Assert.That(completion.Analysis.Attempt, Is.EqualTo(2));
        Assert.That(completion.Analysis.StartedAt, Is.EqualTo(startedAt));
        Assert.That(completion.ExpectedStatus, Is.EqualTo(FileAnalysisStatus.Processing));
        Assert.That(completion.ExpectedJobId, Is.EqualTo(FileAnalysisTestData.JobId));
        Assert.That(harness.ScanCalls, Has.Count.EqualTo(1));
        Assert.That(harness.Saves, Has.Count.EqualTo(1));
        Assert.That(harness.Transaction.CommitCount, Is.EqualTo(1));
    }

    [TestCaseSource(nameof(ClaimConflictCases))]
    public async Task ExecuteAsync_ShouldReturnLatestOutcomeAfterClaimConflict(
        FileAnalysisStatus latestStatus,
        string? latestError)
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File();
        var initial = Pending(FileAnalysisType.MalwareScan, file);
        var latest = FileAnalysisTestData.Analysis(
            file: file, status: latestStatus, publicId: initial.PublicId,
            jobId: PublicId(800_999), errorCode: latestError, attempt: 1);
        harness.Seed(initial, file);
        harness.ScriptAnalysisReads(initial, latest);
        harness.SaveOutcomes.Enqueue(FileAnalysisTestData.Error(ErrorCodes.Common.PreconditionFailed));

        var result = await harness.Execute.ExecuteAsync(Command(initial));

        var dto = FileAnalysisTestData.Success(result);
        Assert.That(dto.Status, Is.EqualTo(latestStatus));
        Assert.That(dto.ErrorCode, Is.EqualTo(latest.ErrorCode));
        Assert.That(dto.RetryScheduled, Is.False);
        Assert.That(dto.OriginalErrorCode, Is.Null);
        var attemptedClaim = harness.AnalysisUpdates.Single();
        Assert.That(attemptedClaim.ExpectedStatus, Is.EqualTo(FileAnalysisStatus.Pending));
        Assert.That(attemptedClaim.ExpectedJobId, Is.Null);
        Assert.That(harness.Transaction.RollbackCount, Is.EqualTo(1));
        Assert.That(harness.Transaction.CommitCount, Is.Zero);
        AssertProcessingCalls(harness, 0);
        Assert.That(harness.FileUpdates, Is.Empty);
        Assert.That(harness.OutcomeEvents, Is.Empty);
        Assert.That(harness.CommittedCalls, Is.Empty);
    }

    [TestCaseSource(nameof(UnavailableTargetCases))]
    public async Task ExecuteAsync_ShouldFailUnavailableTargetWithoutProcessor(
        FileAnalysisStatus initialStatus,
        ContentLifecycleStatus lifecycleStatus,
        SpaceStatus spaceStatus)
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File(status: lifecycleStatus);
        var analysis = initialStatus == FileAnalysisStatus.Pending
            ? Pending(FileAnalysisType.MalwareScan, file)
            : Processing(FileAnalysisType.MalwareScan, file, attempt: 2);
        harness.Seed(analysis, file, spaceStatus);

        var result = await harness.Execute.ExecuteAsync(Command(analysis));

        var dto = FileAnalysisTestData.Success(result);
        var update = harness.AnalysisUpdates.Single();
        Assert.That(update.Analysis.Status, Is.EqualTo(FileAnalysisStatus.Failed));
        Assert.That(update.Analysis.ErrorCode, Is.EqualTo(FileAnalysisTestData.TargetUnavailable));
        Assert.That(update.Analysis.Attempt, Is.EqualTo(initialStatus == FileAnalysisStatus.Pending ? 1 : 2));
        Assert.That(update.ExpectedStatus, Is.EqualTo(initialStatus));
        Assert.That(update.ExpectedJobId, Is.EqualTo(analysis.JobId));
        Assert.That(dto.Status, Is.EqualTo(FileAnalysisStatus.Failed));
        Assert.That(dto.ErrorCode, Is.EqualTo(FileAnalysisTestData.TargetUnavailable));
        Assert.That(dto.OriginalErrorCode, Is.EqualTo(FileAnalysisTestData.TargetUnavailable));
        Assert.That(dto.RetryScheduled, Is.False);
        harness.AssertFailedOutcomeInTransaction(
            analysis.PublicId, FileAnalysisTestData.TargetUnavailable, update.TransactionId);
        AssertProcessingCalls(harness, 0);
        Assert.That(harness.FileUpdates, Is.Empty);
        Assert.That(harness.AnalysisAdds, Is.Empty);
        Assert.That(harness.Transaction.CommitCount, Is.EqualTo(1));
    }

    [TestCaseSource(nameof(MaliciousResultCases))]
    public async Task ExecuteAsync_ShouldApplyMaliciousCompletedOrPartialResult(
        string? warningCode,
        bool purgingAtApply)
    {
        var harness = new FileAnalysisTestHarness();
        var initialFile = FileAnalysisTestData.File();
        var latestFile = FileAnalysisTestData.File(
            status: purgingAtApply ? ContentLifecycleStatus.Purging : ContentLifecycleStatus.Active);
        var analysis = Pending(FileAnalysisType.MalwareScan, initialFile);
        harness.Seed(analysis, initialFile);
        if (purgingAtApply)
        {
            harness.ScriptFileReads(
                initialFile.Id, FileAnalysisTestData.Access(initialFile), FileAnalysisTestData.Access(latestFile));
        }

        harness.MalwareResults.Enqueue(Result.Ok(
            new MalwareScanResult(MalwareScanVerdict.Malicious, "Test.Signature", warningCode)));

        var result = await harness.Execute.ExecuteAsync(Command(analysis));

        var dto = FileAnalysisTestData.Success(result);
        var expectedStatus = warningCode is null ? FileAnalysisStatus.Completed : FileAnalysisStatus.Partial;
        var completion = harness.AnalysisUpdates.Last();
        Assert.That(completion.Analysis.Status, Is.EqualTo(expectedStatus));
        Assert.That(completion.Analysis.ErrorCode, Is.EqualTo(warningCode));
        Assert.That(completion.Analysis.ResultJson, Does.Contain("MALICIOUS"));
        var fileUpdate = harness.FileUpdates.Single();
        Assert.That(fileUpdate.ExpectedVersion, Is.EqualTo(latestFile.Version));
        Assert.That(fileUpdate.File.ScanStatus, Is.EqualTo(FileScanStatus.Malicious));
        Assert.That(fileUpdate.File.Version, Is.EqualTo(latestFile.Version + 1));
        Assert.That(fileUpdate.File.UpdatedAt, Is.EqualTo(FileAnalysisTestData.Now));
        var outcome = harness.OutcomeEvents.Single();
        Assert.That(outcome.Status, Is.EqualTo(expectedStatus));
        Assert.That(outcome.ErrorCode, Is.EqualTo(warningCode));
        Assert.That(outcome.TransactionId, Is.EqualTo(completion.TransactionId));
        var scanEvent = harness.ScanEvents.Single();
        Assert.That(scanEvent.Status, Is.EqualTo(FileScanStatus.Malicious));
        Assert.That(scanEvent.TransactionId, Is.EqualTo(completion.TransactionId));
        Assert.That(harness.Detections, Is.EqualTo(new[] { Detection(latestFile, analysis, completion.TransactionId) }));
        Assert.That(harness.Audits, Is.Empty);
        Assert.That(harness.AuditAlerts, Is.Empty);
        Assert.That(harness.Transaction.CommittedTransactionIds, Does.Contain(completion.TransactionId));
        Assert.That(harness.AnalysisAdds, Is.Empty);
        Assert.That(harness.PlannedEvents, Is.Empty);
        Assert.That(dto.Status, Is.EqualTo(expectedStatus));
        Assert.That(dto.RetryScheduled, Is.False);
    }

    [TestCase(TestName = "FA-02-09 ExecuteAsync_ShouldFailFileScanForPartialPassedVerdict")]
    public async Task ExecuteAsync_ShouldFailFileScanForPartialPassedVerdict()
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File();
        var analysis = Pending(FileAnalysisType.MalwareScan, file);
        harness.Seed(analysis, file);
        harness.MalwareResults.Enqueue(Result.Ok(new MalwareScanResult(
            MalwareScanVerdict.Passed, WarningCode: FileAnalysisTestData.ScanIncomplete)));

        var result = await harness.Execute.ExecuteAsync(Command(analysis));

        var dto = FileAnalysisTestData.Success(result);
        var completion = harness.AnalysisUpdates.Last();
        Assert.That(completion.Analysis.Status, Is.EqualTo(FileAnalysisStatus.Partial));
        Assert.That(completion.Analysis.ErrorCode, Is.EqualTo(FileAnalysisTestData.ScanIncomplete));
        var fileUpdate = harness.FileUpdates.Single();
        Assert.That(fileUpdate.ExpectedVersion, Is.EqualTo(file.Version));
        Assert.That(fileUpdate.File.ScanStatus, Is.EqualTo(FileScanStatus.Failed));
        var outcome = harness.OutcomeEvents.Single();
        Assert.That(outcome.Status, Is.EqualTo(FileAnalysisStatus.Partial));
        Assert.That(outcome.ErrorCode, Is.EqualTo(FileAnalysisTestData.ScanIncomplete));
        Assert.That(harness.ScanEvents.Single().Status, Is.EqualTo(FileScanStatus.Failed));
        Assert.That(harness.Detections, Is.Empty);
        Assert.That(harness.Transaction.CommittedTransactionIds, Does.Contain(completion.TransactionId));
        Assert.That(dto.Status, Is.EqualTo(FileAnalysisStatus.Partial));
        Assert.That(dto.ErrorCode, Is.EqualTo(FileAnalysisTestData.ScanIncomplete));
        Assert.That(dto.RetryScheduled, Is.False);
    }

    [TestCaseSource(nameof(PassedWithoutFileMutationCases))]
    public async Task ExecuteAsync_ShouldCompletePassedScanWithoutChangingIneligibleFile(
        FileScanStatus latestScanStatus,
        ContentLifecycleStatus latestLifecycle,
        SpaceStatus latestSpaceStatus)
    {
        var harness = new FileAnalysisTestHarness();
        var initialFile = FileAnalysisTestData.File();
        var latestFile = FileAnalysisTestData.File(
            status: latestLifecycle, scanStatus: latestScanStatus, name: "Renamed concurrently.pdf");
        var analysis = Pending(FileAnalysisType.MalwareScan, initialFile);
        harness.Seed(analysis, initialFile);
        harness.ScriptFileReads(
            initialFile.Id,
            FileAnalysisTestData.Access(initialFile),
            FileAnalysisTestData.Access(latestFile, latestSpaceStatus));
        harness.MalwareResults.Enqueue(Result.Ok(new MalwareScanResult(MalwareScanVerdict.Passed)));

        var result = await harness.Execute.ExecuteAsync(Command(analysis));

        var dto = FileAnalysisTestData.Success(result);
        var completion = harness.AnalysisUpdates.Last();
        Assert.That(completion.Analysis.Status, Is.EqualTo(FileAnalysisStatus.Completed));
        Assert.That(harness.OutcomeEvents.Single().Status, Is.EqualTo(FileAnalysisStatus.Completed));
        Assert.That(harness.FileUpdates, Is.Empty);
        Assert.That(harness.ScanEvents, Is.Empty);
        Assert.That(harness.Transaction.CommittedTransactionIds, Does.Contain(completion.TransactionId));
        Assert.That(dto.Status, Is.EqualTo(FileAnalysisStatus.Completed));
    }

    [TestCaseSource(nameof(FirstMetadataCases))]
    public async Task ExecuteAsync_ShouldApplyFirstMetadataResultTagAndThumbnailPlan(
        string previewKind,
        FileScanStatus scanStatus)
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File(
            status: ContentLifecycleStatus.Trashed, scanStatus: scanStatus, mimeType: "application/octet-stream");
        var analysis = Pending(FileAnalysisType.Metadata, file);
        harness.Seed(analysis, file, SpaceStatus.Archived, MountStatus.Archived);
        harness.KeyedAutoTag = FileAnalysisTestData.AutoTag();
        harness.PreviewKind = previewKind;
        harness.MetadataResults.Enqueue(Result.Ok(
            new MetadataExtractionResult("image", "png", "image/png", 0.99)));

        var result = await harness.Execute.ExecuteAsync(Command(analysis));

        var dto = FileAnalysisTestData.Success(result);
        Assert.That(harness.ScanCalls, Is.Empty);
        Assert.That(harness.MetadataCalls, Has.Count.EqualTo(1));
        var completion = harness.AnalysisUpdates.Last();
        Assert.That(completion.Analysis.Status, Is.EqualTo(FileAnalysisStatus.Completed));
        using (var json = JsonDocument.Parse(completion.Analysis.ResultJson!))
        {
            Assert.That(json.RootElement.GetProperty("magikaGroup").GetString(), Is.EqualTo("image"));
            Assert.That(json.RootElement.GetProperty("previewKind").GetString(), Is.EqualTo(previewKind));
            Assert.That(json.RootElement.GetProperty("magikaLabel").GetString(), Is.EqualTo("png"));
            Assert.That(json.RootElement.GetProperty("magikaMimeType").GetString(), Is.EqualTo("image/png"));
        }

        var pointer = harness.PointerAdvances.Single();
        Assert.That(pointer.Analysis.PublicId, Is.EqualTo(analysis.PublicId));
        var tag = harness.TagAdds.Single().Link;
        Assert.That(tag.FileId, Is.EqualTo(file.Id));
        Assert.That(tag.TagId, Is.EqualTo(harness.KeyedAutoTag.Id));
        Assert.That(tag.CreatedByUserId, Is.Null);
        Assert.That(harness.AutoTagReads, Is.EqualTo(new[]
        {
            new RecordedAutoTagRead(AutoTagLookup.Key, file.SpaceId, "magika:image", completion.TransactionId),
        }));
        Assert.That(harness.TagCreates, Is.Empty);
        Assert.That(harness.TagUpdates, Is.Empty);
        Assert.That(harness.TagCreatedEvents, Is.Empty);
        Assert.That(harness.TagEvents.Single().FilePublicId, Is.EqualTo(file.PublicId));
        var fileUpdate = harness.FileUpdates.Single();
        Assert.That(fileUpdate.ExpectedVersion, Is.EqualTo(file.Version));
        Assert.That(fileUpdate.File.Version, Is.EqualTo(file.Version + 1));
        Assert.That(fileUpdate.File.UpdatedAt, Is.EqualTo(FileAnalysisTestData.Now));
        Assert.That(fileUpdate.File.MimeType, Is.EqualTo(file.MimeType));
        var thumbnail = harness.AnalysisAdds.Single().Analysis;
        Assert.That(thumbnail.AnalysisType, Is.EqualTo(FileAnalysisType.Thumbnail));
        Assert.That(thumbnail.ExecutionSequence, Is.EqualTo(1));
        Assert.That(thumbnail.Attempt, Is.Zero);
        Assert.That(thumbnail.Status, Is.EqualTo(FileAnalysisStatus.Pending));
        var planned = harness.PlannedEvents.Single();
        Assert.That(planned.AnalysisPublicId, Is.EqualTo(thumbnail.PublicId));
        Assert.That(planned.TransactionId, Is.EqualTo(completion.TransactionId));
        Assert.That(pointer.TransactionId, Is.EqualTo(completion.TransactionId));
        Assert.That(harness.TagAdds.Single().TransactionId, Is.EqualTo(completion.TransactionId));
        Assert.That(fileUpdate.TransactionId, Is.EqualTo(completion.TransactionId));
        Assert.That(harness.OutcomeEvents.Single().Status, Is.EqualTo(FileAnalysisStatus.Completed));
        Assert.That(harness.Transaction.CommittedTransactionIds, Does.Contain(completion.TransactionId));
        Assert.That(dto.Status, Is.EqualTo(FileAnalysisStatus.Completed));
    }

    [TestCaseSource(nameof(MetadataWithoutDerivativesCases))]
    public async Task ExecuteAsync_ShouldApplyMetadataWithoutTagOrThumbnail(
        string group,
        string? warningCode)
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File(sizeBytes: 0, mimeType: "application/octet-stream");
        var analysis = Pending(FileAnalysisType.Metadata, file);
        harness.Seed(analysis, file);
        harness.PreviewKind = null;
        harness.MetadataResults.Enqueue(Result.Ok(
            new MetadataExtractionResult(group, "data", "application/octet-stream", 0.8, warningCode)));

        var result = await harness.Execute.ExecuteAsync(Command(analysis));

        var dto = FileAnalysisTestData.Success(result);
        var expectedStatus = warningCode is null ? FileAnalysisStatus.Completed : FileAnalysisStatus.Partial;
        var completion = harness.AnalysisUpdates.Last();
        Assert.That(completion.Analysis.Status, Is.EqualTo(expectedStatus));
        Assert.That(completion.Analysis.ErrorCode, Is.EqualTo(warningCode));
        Assert.That(harness.PointerAdvances.Single().Analysis.PublicId, Is.EqualTo(analysis.PublicId));
        Assert.That(harness.OutcomeEvents.Single().Status, Is.EqualTo(expectedStatus));
        Assert.That(harness.OutcomeEvents.Single().ErrorCode, Is.EqualTo(warningCode));
        Assert.That(harness.TagAdds, Is.Empty);
        Assert.That(harness.TagEvents, Is.Empty);
        Assert.That(harness.AnalysisAdds, Is.Empty);
        Assert.That(harness.PlannedEvents, Is.Empty);
        Assert.That(harness.FileUpdates, Is.Empty);
        Assert.That(dto.Status, Is.EqualTo(expectedStatus));
    }

    [TestCase(TestName = "FA-02-13 ExecuteAsync_ShouldAdvanceNewerMetadataWithoutFirstResultSideEffects")]
    public async Task ExecuteAsync_ShouldAdvanceNewerMetadataWithoutFirstResultSideEffects()
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File(mimeType: "application/octet-stream");
        var analysis = Pending(FileAnalysisType.Metadata, file, sequence: 3);
        var existingThumbnail = FileAnalysisTestData.Analysis(
            id: 502, file: file, type: FileAnalysisType.Thumbnail,
            status: FileAnalysisStatus.Failed, sequence: 1);
        harness.Seed(analysis, file);
        harness.Seed(existingThumbnail);
        harness.PointerOutcomes.Enqueue(new FileAnalysisResultPointerUpdate(true, false));
        harness.PreviewKind = "IMAGE";
        harness.MetadataResults.Enqueue(Result.Ok(new MetadataExtractionResult("image", "png", "image/png", 0.9)));

        var result = await harness.Execute.ExecuteAsync(Command(analysis));

        FileAnalysisTestData.Success(result);
        Assert.That(harness.PointerAdvances.Single().Analysis.ExecutionSequence, Is.EqualTo(3));
        Assert.That(harness.FileUpdates, Is.Empty);
        Assert.That(harness.AutoTagReads, Is.Empty);
        Assert.That(harness.TagAdds, Is.Empty);
        Assert.That(harness.TagEvents, Is.Empty);
        Assert.That(harness.AnalysisAdds, Is.Empty);
        Assert.That(harness.PlannedEvents, Is.Empty);
        Assert.That(harness.OutcomeEvents.Single().Status, Is.EqualTo(FileAnalysisStatus.Completed));
        Assert.That(harness.AnalysisUpdates.Count(item => item.Analysis.PublicId == existingThumbnail.PublicId), Is.Zero);
    }

    [TestCaseSource(nameof(PointerNotAdvancedCases))]
    public async Task ExecuteAsync_ShouldRecordCompletionWithoutSideEffectsWhenPointerDoesNotAdvance(
        FileAnalysisType type)
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File();
        var analysis = Pending(type, file, sequence: 2);
        harness.Seed(analysis, file);
        harness.PointerOutcomes.Enqueue(new FileAnalysisResultPointerUpdate(false, false));
        if (type == FileAnalysisType.Metadata)
        {
            harness.KeyedAutoTag = FileAnalysisTestData.AutoTag();
            harness.MetadataResults.Enqueue(Result.Ok(new MetadataExtractionResult("image", "png", "image/png", 0.9)));
        }
        else
        {
            SeedThumbnailPrerequisite(harness, file);
            harness.ThumbnailResults.Enqueue(Result.Ok(new ThumbnailGenerationResult("derived/not-advanced.webp")));
        }

        var result = await harness.Execute.ExecuteAsync(Command(analysis));

        var dto = FileAnalysisTestData.Success(result);
        var completion = harness.AnalysisUpdates.Last();
        Assert.That(completion.Analysis.Status, Is.EqualTo(FileAnalysisStatus.Completed));
        Assert.That(harness.PointerAdvances, Has.Count.EqualTo(1));
        Assert.That(harness.OutcomeEvents.Single().Status, Is.EqualTo(FileAnalysisStatus.Completed));
        Assert.That(harness.FileUpdates, Is.Empty);
        Assert.That(harness.TagAdds, Is.Empty);
        Assert.That(harness.AnalysisAdds, Is.Empty);
        Assert.That(harness.DeletedAssetKeys, Is.Empty);
        Assert.That(dto.Status, Is.EqualTo(FileAnalysisStatus.Completed));
    }

    [TestCaseSource(nameof(UnavailableMetadataResultCases))]
    public async Task ExecuteAsync_ShouldRecordMetadataWithoutApplyingToUnavailableTarget(
        string? warningCode,
        ContentLifecycleStatus lifecycleStatus,
        SpaceStatus spaceStatus)
    {
        var harness = new FileAnalysisTestHarness();
        var initialFile = FileAnalysisTestData.File();
        var latestFile = FileAnalysisTestData.File(status: lifecycleStatus);
        var analysis = Pending(FileAnalysisType.Metadata, initialFile);
        harness.Seed(analysis, initialFile);
        harness.ScriptFileReads(
            initialFile.Id,
            FileAnalysisTestData.Access(initialFile),
            FileAnalysisTestData.Access(latestFile, spaceStatus));
        harness.KeyedAutoTag = FileAnalysisTestData.AutoTag();
        harness.MetadataResults.Enqueue(Result.Ok(
            new MetadataExtractionResult("image", "png", "image/png", 0.9, warningCode)));

        var result = await harness.Execute.ExecuteAsync(Command(analysis));

        var dto = FileAnalysisTestData.Success(result);
        var expectedStatus = warningCode is null ? FileAnalysisStatus.Completed : FileAnalysisStatus.Partial;
        var completion = harness.AnalysisUpdates.Last();
        Assert.That(completion.Analysis.Status, Is.EqualTo(expectedStatus));
        Assert.That(completion.Analysis.ErrorCode, Is.EqualTo(warningCode));
        Assert.That(completion.ExpectedStatus, Is.EqualTo(FileAnalysisStatus.Processing));
        Assert.That(completion.ExpectedJobId, Is.EqualTo(FileAnalysisTestData.JobId));
        var outcome = harness.OutcomeEvents.Single();
        Assert.That(outcome.Status, Is.EqualTo(expectedStatus));
        Assert.That(outcome.ErrorCode, Is.EqualTo(warningCode));
        Assert.That(outcome.TransactionId, Is.EqualTo(completion.TransactionId));
        Assert.That(harness.Transaction.CommittedTransactionIds, Does.Contain(completion.TransactionId));
        Assert.That(harness.PointerAdvances, Is.Empty);
        Assert.That(harness.AutoTagReads, Is.Empty);
        Assert.That(harness.TagAdds, Is.Empty);
        Assert.That(harness.TagEvents, Is.Empty);
        Assert.That(harness.AnalysisAdds, Is.Empty);
        Assert.That(harness.PlannedEvents, Is.Empty);
        Assert.That(harness.FileUpdates, Is.Empty);
        Assert.That(dto.Status, Is.EqualTo(expectedStatus));
        Assert.That(dto.ErrorCode, Is.EqualTo(warningCode));
        Assert.That(dto.RetryScheduled, Is.False);
        Assert.That(dto.OriginalErrorCode, Is.Null);
    }

    [TestCase(TestName = "FA-02-16 ExecuteAsync_ShouldApplyThumbnailResultWithoutLeakingAssetReferences")]
    public async Task ExecuteAsync_ShouldApplyThumbnailResultWithoutLeakingAssetReferences()
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File(version: 6);
        var previous = FileAnalysisTestData.Analysis(
            id: 510, file: file, type: FileAnalysisType.Thumbnail,
            status: FileAnalysisStatus.Completed, sequence: 1,
            resultJson: "{\"storageObjectKey\":\"derived/previous.webp\"}");
        var analysis = Pending(FileAnalysisType.Thumbnail, file, sequence: 2);
        harness.Seed(analysis, file);
        harness.Seed(previous);
        SeedThumbnailPrerequisite(harness, file);
        var generated = new ThumbnailGenerationResult(
            "derived/current-16.webp", "image/webp", 640, 480, 4_096);
        harness.ThumbnailResults.Enqueue(Result.Ok(generated));

        var result = await harness.Execute.ExecuteAsync(Command(analysis));

        var dto = FileAnalysisTestData.Success(result);
        var call = harness.ThumbnailCalls.Single();
        Assert.That(call.FilePublicId, Is.EqualTo(file.PublicId));
        Assert.That(call.AnalysisPublicId, Is.EqualTo(analysis.PublicId));
        Assert.That(call.PreviewKind, Is.EqualTo("IMAGE"));
        Assert.That(call.Source.StorageObjectKey, Is.EqualTo(file.StorageObjectKey));
        var completion = harness.AnalysisUpdates.Last();
        Assert.That(completion.Analysis.Status, Is.EqualTo(FileAnalysisStatus.Completed));
        using (var json = JsonDocument.Parse(completion.Analysis.ResultJson!))
        {
            Assert.That(json.RootElement.GetProperty("storageObjectKey").GetString(),
                Is.EqualTo(generated.StorageObjectKey));
            Assert.That(json.RootElement.GetProperty("contentType").GetString(), Is.EqualTo("image/webp"));
            Assert.That(json.RootElement.GetProperty("width").GetInt32(), Is.EqualTo(640));
            Assert.That(json.RootElement.GetProperty("height").GetInt32(), Is.EqualTo(480));
            Assert.That(json.RootElement.GetProperty("sizeBytes").GetInt64(), Is.EqualTo(4_096));
        }

        var pointer = harness.PointerAdvances.Single();
        Assert.That(pointer.Analysis.PublicId, Is.EqualTo(analysis.PublicId));
        Assert.That(pointer.Analysis.ExecutionSequence, Is.EqualTo(2));
        Assert.That(pointer.TransactionId, Is.EqualTo(completion.TransactionId));
        var outcome = harness.OutcomeEvents.Single();
        Assert.That(outcome.Status, Is.EqualTo(FileAnalysisStatus.Completed));
        Assert.That(outcome.TransactionId, Is.EqualTo(completion.TransactionId));
        Assert.That(harness.FileUpdates, Is.Empty);
        Assert.That(harness.DeletedAssetKeys, Is.Empty);
        Assert.That(harness.AnalysisUpdates.Select(item => item.Analysis.PublicId),
            Does.Not.Contain(previous.PublicId));
        var eventPayload = JsonSerializer.Serialize(harness.OutcomeEvents);
        Assert.That(eventPayload, Does.Not.Contain(generated.StorageObjectKey));
        Assert.That(eventPayload, Does.Not.Contain(file.StorageObjectKey));
        Assert.That(eventPayload, Does.Not.Contain(file.Sha256Checksum));
        Assert.That(dto.Status, Is.EqualTo(FileAnalysisStatus.Completed));
        Assert.That(dto.RetryScheduled, Is.False);
    }

    [TestCaseSource(nameof(UnavailableThumbnailResultCases))]
    public async Task ExecuteAsync_ShouldFailThumbnailAndDeleteOnlyCurrentAssetForUnavailableTarget(
        ContentLifecycleStatus lifecycleStatus,
        SpaceStatus spaceStatus,
        bool deletionFails)
    {
        var harness = new FileAnalysisTestHarness();
        var initialFile = FileAnalysisTestData.File();
        var latestFile = FileAnalysisTestData.File(status: lifecycleStatus);
        var analysis = Pending(FileAnalysisType.Thumbnail, initialFile);
        harness.Seed(analysis, initialFile);
        harness.ScriptFileReads(
            initialFile.Id,
            FileAnalysisTestData.Access(initialFile),
            FileAnalysisTestData.Access(latestFile, spaceStatus));
        SeedThumbnailPrerequisite(harness, initialFile);
        const string assetKey = "derived/unavailable-current.webp";
        harness.ThumbnailResults.Enqueue(Result.Ok(new ThumbnailGenerationResult(assetKey)));
        if (deletionFails)
        {
            harness.ThumbnailDeleteFailure = FileAnalysisTestData.Error(ErrorCodes.Common.DependencyUnavailable);
        }

        var result = await harness.Execute.ExecuteAsync(Command(analysis));

        var dto = FileAnalysisTestData.Success(result);
        var failure = harness.AnalysisUpdates.Last();
        Assert.That(failure.Analysis.Status, Is.EqualTo(FileAnalysisStatus.Failed));
        Assert.That(failure.Analysis.ErrorCode, Is.EqualTo(FileAnalysisTestData.TargetUnavailable));
        Assert.That(failure.ExpectedStatus, Is.EqualTo(FileAnalysisStatus.Processing));
        Assert.That(failure.ExpectedJobId, Is.EqualTo(FileAnalysisTestData.JobId));
        harness.AssertFailedOutcomeInTransaction(
            analysis.PublicId, FileAnalysisTestData.TargetUnavailable, failure.TransactionId);
        Assert.That(harness.PointerAdvances, Is.Empty);
        Assert.That(harness.FileUpdates, Is.Empty);
        Assert.That(harness.AnalysisAdds, Is.Empty);
        Assert.That(harness.PlannedEvents, Is.Empty);
        Assert.That(harness.DeletedAssetKeys, Is.EqualTo(new[] { assetKey }));
        Assert.That(harness.Calls.IndexOf("processor.thumbnail-delete"),
            Is.GreaterThan(harness.Calls.LastIndexOf("transaction.commit")));
        Assert.That(dto.Status, Is.EqualTo(FileAnalysisStatus.Failed));
        Assert.That(dto.ErrorCode, Is.EqualTo(FileAnalysisTestData.TargetUnavailable));
        Assert.That(dto.OriginalErrorCode, Is.EqualTo(FileAnalysisTestData.TargetUnavailable));
        Assert.That(dto.RetryScheduled, Is.False);
    }

    [TestCaseSource(nameof(LateResultCases))]
    public async Task ExecuteAsync_ShouldDiscardLateResultAndCleanUpOnlyFailedThumbnail(
        FileAnalysisType type,
        FileAnalysisStatus latestStatus,
        string? latestError)
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File();
        var analysis = Processing(type, file);
        var latest = FileAnalysisTestData.Analysis(
            id: analysis.Id, file: file, type: type, status: latestStatus,
            publicId: analysis.PublicId, sequence: analysis.ExecutionSequence,
            attempt: analysis.Attempt, jobId: PublicId(800_999), createdAt: analysis.CreatedAt,
            startedAt: analysis.StartedAt, errorCode: latestError);
        harness.Seed(analysis, file);
        harness.ScriptAnalysisReads(analysis, latest);
        const string assetKey = "derived/late-result.webp";
        if (type == FileAnalysisType.MalwareScan)
        {
            harness.MalwareResults.Enqueue(Result.Ok(new MalwareScanResult(MalwareScanVerdict.Passed)));
        }
        else
        {
            SeedThumbnailPrerequisite(harness, file);
            harness.ThumbnailResults.Enqueue(Result.Ok(new ThumbnailGenerationResult(assetKey)));
        }

        var result = await harness.Execute.ExecuteAsync(Command(analysis));

        var dto = FileAnalysisTestData.Success(result);
        Assert.That(dto.Status, Is.EqualTo(latest.Status));
        Assert.That(dto.ErrorCode, Is.EqualTo(latest.ErrorCode));
        Assert.That(dto.RetryScheduled, Is.False);
        AssertProcessingCalls(harness, 1);
        Assert.That(harness.AnalysisUpdates, Is.Empty);
        Assert.That(harness.AnalysisAdds, Is.Empty);
        Assert.That(harness.FileUpdates, Is.Empty);
        Assert.That(harness.PointerAdvances, Is.Empty);
        Assert.That(harness.OutcomeEvents, Is.Empty);
        Assert.That(harness.PlannedEvents, Is.Empty);
        Assert.That(harness.Saves, Is.Empty);
        if (type == FileAnalysisType.Thumbnail && latestStatus == FileAnalysisStatus.Failed)
        {
            Assert.That(harness.DeletedAssetKeys, Is.EqualTo(new[] { assetKey }));
        }
        else
        {
            Assert.That(harness.DeletedAssetKeys, Is.Empty);
        }
    }

    [TestCase(TestName = "FA-02-19 ExecuteAsync_ShouldFailInvalidMetadataSchemaWithoutRetryOrDerivatives")]
    public async Task ExecuteAsync_ShouldFailInvalidMetadataSchemaWithoutRetryOrDerivatives()
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File();
        var analysis = Pending(FileAnalysisType.Metadata, file);
        harness.Seed(analysis, file);
        harness.KeyedAutoTag = FileAnalysisTestData.AutoTag();
        harness.MetadataResults.Enqueue(Result.Ok(
            new MetadataExtractionResult(" ", "unknown", "application/octet-stream", 0.2)));

        var result = await harness.Execute.ExecuteAsync(Command(analysis));

        var dto = FileAnalysisTestData.Success(result);
        var failure = harness.AnalysisUpdates.Last();
        Assert.That(failure.Analysis.Status, Is.EqualTo(FileAnalysisStatus.Failed));
        Assert.That(failure.Analysis.ErrorCode, Is.EqualTo(ErrorCodes.FileAnalysis.SchemaInvalid));
        harness.AssertFailedOutcomeInTransaction(
            analysis.PublicId, ErrorCodes.FileAnalysis.SchemaInvalid, failure.TransactionId);
        Assert.That(harness.PointerAdvances, Is.Empty);
        Assert.That(harness.AutoTagReads, Is.Empty);
        Assert.That(harness.TagAdds, Is.Empty);
        Assert.That(harness.AnalysisAdds, Is.Empty);
        Assert.That(harness.PlannedEvents, Is.Empty);
        Assert.That(harness.FileUpdates, Is.Empty);
        Assert.That(dto.Status, Is.EqualTo(FileAnalysisStatus.Failed));
        Assert.That(dto.ErrorCode, Is.EqualTo(ErrorCodes.FileAnalysis.SchemaInvalid));
        Assert.That(dto.OriginalErrorCode, Is.EqualTo(ErrorCodes.FileAnalysis.SchemaInvalid));
        Assert.That(dto.RetryScheduled, Is.False);
    }

    [TestCaseSource(nameof(TransientFailureCases))]
    public async Task ExecuteAsync_ShouldScheduleRetryForTransientFailure(string errorCode)
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File();
        var analysis = Pending(FileAnalysisType.MalwareScan, file, attempt: 1);
        harness.Seed(analysis, file);
        harness.MalwareResults.Enqueue(Result.Fail<MalwareScanResult>(FileAnalysisTestData.Error(errorCode)));

        var result = await harness.Execute.ExecuteAsync(Command(analysis));

        var dto = FileAnalysisTestData.Success(result);
        var failure = harness.AnalysisUpdates.Last();
        Assert.That(failure.Analysis.Status, Is.EqualTo(FileAnalysisStatus.Failed));
        Assert.That(failure.Analysis.ErrorCode, Is.EqualTo(errorCode));
        Assert.That(failure.Analysis.Attempt, Is.EqualTo(2));
        var retry = harness.AnalysisAdds.Single();
        Assert.That(retry.Analysis.FileId, Is.EqualTo(file.Id));
        Assert.That(retry.Analysis.AnalysisType, Is.EqualTo(FileAnalysisType.MalwareScan));
        Assert.That(retry.Analysis.ExecutionSequence, Is.EqualTo(analysis.ExecutionSequence + 1));
        Assert.That(retry.Analysis.Status, Is.EqualTo(FileAnalysisStatus.Pending));
        Assert.That(retry.Analysis.Attempt, Is.EqualTo(2));
        Assert.That(retry.Analysis.SchemaVersion, Is.EqualTo(analysis.SchemaVersion));
        Assert.That(retry.Analysis.Provider, Is.EqualTo(analysis.Provider));
        Assert.That(retry.Analysis.ModelVersion, Is.EqualTo(analysis.ModelVersion));
        Assert.That(retry.TransactionId, Is.EqualTo(failure.TransactionId));
        var planned = harness.PlannedEvents.Single();
        Assert.That(planned.AnalysisPublicId, Is.EqualTo(retry.Analysis.PublicId));
        Assert.That(planned.AvailableAt, Is.EqualTo(FileAnalysisTestData.Now.AddSeconds(30)));
        Assert.That(planned.TransactionId, Is.EqualTo(failure.TransactionId));
        harness.AssertFailedOutcomeInTransaction(analysis.PublicId, errorCode, failure.TransactionId);
        Assert.That(harness.FileUpdates, Is.Empty);
        Assert.That(harness.ScanEvents, Is.Empty);
        Assert.That(harness.Transaction.CommitCount, Is.EqualTo(2));
        Assert.That(dto.Status, Is.EqualTo(FileAnalysisStatus.Failed));
        Assert.That(dto.ErrorCode, Is.EqualTo(errorCode));
        Assert.That(dto.OriginalErrorCode, Is.EqualTo(errorCode));
        Assert.That(dto.RetryScheduled, Is.True);
    }

    [TestCaseSource(nameof(TerminalFailureCases))]
    public async Task ExecuteAsync_ShouldRecordTerminalDerivativeFailureWithoutMovingExistingResult(
        FileAnalysisType type,
        string errorCode)
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File();
        var previous = FileAnalysisTestData.Analysis(
            id: 510, file: file, type: type, status: FileAnalysisStatus.Completed, sequence: 1,
            resultJson: type == FileAnalysisType.Thumbnail
                ? "{\"storageObjectKey\":\"derived/previous-terminal.webp\"}"
                : null);
        var analysis = Pending(type, file, attempt: 1, sequence: 2);
        harness.Seed(analysis, file);
        harness.Seed(previous);
        if (type == FileAnalysisType.Metadata)
        {
            harness.MetadataResults.Enqueue(Result.Fail<MetadataExtractionResult>(FileAnalysisTestData.Error(errorCode)));
        }
        else
        {
            SeedThumbnailPrerequisite(harness, file);
            harness.ThumbnailResults.Enqueue(Result.Fail<ThumbnailGenerationResult>(FileAnalysisTestData.Error(errorCode)));
        }

        var result = await harness.Execute.ExecuteAsync(Command(analysis));

        var dto = FileAnalysisTestData.Success(result);
        var failure = harness.AnalysisUpdates.Last();
        Assert.That(failure.Analysis.Status, Is.EqualTo(FileAnalysisStatus.Failed));
        Assert.That(failure.Analysis.ErrorCode, Is.EqualTo(errorCode));
        harness.AssertFailedOutcomeInTransaction(analysis.PublicId, errorCode, failure.TransactionId);
        Assert.That(harness.AnalysisAdds, Is.Empty);
        Assert.That(harness.PlannedEvents, Is.Empty);
        Assert.That(harness.PointerAdvances, Is.Empty);
        Assert.That(harness.FileUpdates, Is.Empty);
        Assert.That(harness.DeletedAssetKeys, Is.Empty);
        Assert.That(harness.AnalysisUpdates.Select(item => item.Analysis.PublicId),
            Does.Not.Contain(previous.PublicId));
        Assert.That(dto.Status, Is.EqualTo(FileAnalysisStatus.Failed));
        Assert.That(dto.ErrorCode, Is.EqualTo(errorCode));
        Assert.That(dto.OriginalErrorCode, Is.EqualTo(errorCode));
        Assert.That(dto.RetryScheduled, Is.False);
    }

    [TestCaseSource(nameof(ExhaustedMalwareFailureCases))]
    public async Task ExecuteAsync_ShouldFailFileScanWhenMalwareRetriesAreExhausted(
        int attempt,
        int sequence)
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File(version: 6);
        var analysis = Pending(FileAnalysisType.MalwareScan, file, attempt: attempt, sequence: sequence);
        harness.Seed(analysis, file);
        harness.MalwareResults.Enqueue(Result.Fail<MalwareScanResult>(
            FileAnalysisTestData.Error(FileAnalysisTestData.ProviderFailed)));

        var result = await harness.Execute.ExecuteAsync(Command(analysis));

        var dto = FileAnalysisTestData.Success(result);
        var failure = harness.AnalysisUpdates.Last();
        Assert.That(failure.Analysis.Status, Is.EqualTo(FileAnalysisStatus.Failed));
        Assert.That(failure.Analysis.ErrorCode, Is.EqualTo(FileAnalysisTestData.ProviderFailed));
        var fileUpdate = harness.FileUpdates.Single();
        Assert.That(fileUpdate.ExpectedVersion, Is.EqualTo(6));
        Assert.That(fileUpdate.File.ScanStatus, Is.EqualTo(FileScanStatus.Failed));
        Assert.That(fileUpdate.File.Version, Is.EqualTo(7));
        Assert.That(fileUpdate.File.UpdatedAt, Is.EqualTo(FileAnalysisTestData.Now));
        Assert.That(fileUpdate.TransactionId, Is.EqualTo(failure.TransactionId));
        var scanEvent = harness.ScanEvents.Single();
        Assert.That(scanEvent.Status, Is.EqualTo(FileScanStatus.Failed));
        Assert.That(scanEvent.TransactionId, Is.EqualTo(failure.TransactionId));
        harness.AssertFailedOutcomeInTransaction(
            analysis.PublicId, FileAnalysisTestData.ProviderFailed, failure.TransactionId);
        Assert.That(harness.AnalysisAdds, Is.Empty);
        Assert.That(harness.PlannedEvents, Is.Empty);
        Assert.That(dto.Status, Is.EqualTo(FileAnalysisStatus.Failed));
        Assert.That(dto.ErrorCode, Is.EqualTo(FileAnalysisTestData.ProviderFailed));
        Assert.That(dto.OriginalErrorCode, Is.EqualTo(FileAnalysisTestData.ProviderFailed));
        Assert.That(dto.RetryScheduled, Is.False);
    }

    [TestCase(TestName = "FA-02-23 ExecuteAsync_ShouldRetryResultApplicationWithLatestSnapshots")]
    public async Task ExecuteAsync_ShouldRetryResultApplicationWithLatestSnapshots()
    {
        var harness = new FileAnalysisTestHarness();
        var initialFile = FileAnalysisTestData.File(version: 4, name: "Original.pdf");
        var firstApplyFile = FileAnalysisTestData.File(version: 7, name: "Renamed before first apply.pdf");
        var retryFile = FileAnalysisTestData.File(version: 8, name: "Renamed before retry.pdf");
        var analysis = Pending(FileAnalysisType.Metadata, initialFile);
        harness.Seed(analysis, initialFile);
        harness.ScriptAnalysisReads(
            analysis, OwnedProcessing(analysis, initialFile), OwnedProcessing(analysis, initialFile));
        harness.ScriptFileReads(
            initialFile.Id,
            FileAnalysisTestData.Access(initialFile),
            FileAnalysisTestData.Access(firstApplyFile),
            FileAnalysisTestData.Access(retryFile));
        harness.KeyedAutoTag = FileAnalysisTestData.AutoTag();
        harness.PreviewKind = "TEXT";
        harness.MetadataResults.Enqueue(Result.Ok(
            new MetadataExtractionResult("image", "png", "image/png", 0.9)));
        harness.SaveOutcomes.Enqueue(null);
        harness.SaveOutcomes.Enqueue(FileAnalysisTestData.Error(ErrorCodes.Common.PreconditionFailed));
        harness.SaveOutcomes.Enqueue(null);

        var result = await harness.Execute.ExecuteAsync(Command(analysis));

        var dto = FileAnalysisTestData.Success(result);
        Assert.That(harness.MetadataCalls, Has.Count.EqualTo(1));
        Assert.That(harness.AnalysisUpdates, Has.Count.EqualTo(3));
        var conflicted = harness.AnalysisUpdates[1];
        var committed = harness.AnalysisUpdates[2];
        Assert.That(conflicted.Analysis.Status, Is.EqualTo(FileAnalysisStatus.Completed));
        Assert.That(committed.Analysis.Status, Is.EqualTo(FileAnalysisStatus.Completed));
        Assert.That(harness.Transaction.RolledBackTransactionIds, Does.Contain(conflicted.TransactionId));
        Assert.That(harness.Transaction.CommittedTransactionIds, Does.Contain(committed.TransactionId));
        Assert.That(harness.FileUpdates, Has.Count.EqualTo(2));
        Assert.That(harness.FileUpdates[0].ExpectedVersion, Is.EqualTo(7));
        Assert.That(harness.FileUpdates[1].ExpectedVersion, Is.EqualTo(8));
        Assert.That(harness.FileUpdates[1].File.Name, Is.EqualTo(retryFile.Name));
        Assert.That(harness.FileUpdates[1].File.Version, Is.EqualTo(9));
        Assert.That(harness.FileUpdates[1].File.UpdatedAt, Is.EqualTo(FileAnalysisTestData.Now));
        Assert.That(harness.PointerAdvances, Has.Count.EqualTo(2));
        Assert.That(harness.TagAdds, Has.Count.EqualTo(2));
        Assert.That(harness.OutcomeEvents, Has.Count.EqualTo(2));
        Assert.That(harness.CommittedCalls.Count(call => call == "analysis.advance-pointer"), Is.EqualTo(1));
        Assert.That(harness.CommittedCalls.Count(call => call == "file-tag.add"), Is.EqualTo(1));
        Assert.That(harness.CommittedCalls.Count(call => call == "file.update"), Is.EqualTo(1));
        Assert.That(harness.CommittedCalls.Count(call => call == "analysis.event-outcome"), Is.EqualTo(1));
        Assert.That(harness.Transaction.CommitCount, Is.EqualTo(2));
        Assert.That(harness.Transaction.RollbackCount, Is.EqualTo(1));
        Assert.That(dto.Status, Is.EqualTo(FileAnalysisStatus.Completed));
    }

    [TestCase(TestName = "FA-02-24 ExecuteAsync_ShouldRollbackAllResultWritesWhenOutcomeEventSaveFails")]
    public async Task ExecuteAsync_ShouldRollbackAllResultWritesWhenOutcomeEventSaveFails()
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File();
        var analysis = Pending(FileAnalysisType.Metadata, file);
        harness.Seed(analysis, file);
        harness.KeyedAutoTag = FileAnalysisTestData.AutoTag();
        harness.PreviewKind = "IMAGE";
        harness.MetadataResults.Enqueue(Result.Ok(
            new MetadataExtractionResult("image", "png", "image/png", 0.9)));
        harness.SaveOutcomes.Enqueue(null);
        harness.SaveOutcomes.Enqueue(FileAnalysisTestData.Error(ErrorCodes.Common.DependencyUnavailable));

        var result = await harness.Execute.ExecuteAsync(Command(analysis));

        FileAnalysisTestData.Failure(result, ErrorCodes.Common.DependencyUnavailable);
        Assert.That(harness.MetadataCalls, Has.Count.EqualTo(1));
        var claim = harness.AnalysisUpdates.First();
        var completion = harness.AnalysisUpdates.Last();
        Assert.That(claim.Analysis.Status, Is.EqualTo(FileAnalysisStatus.Processing));
        Assert.That(completion.Analysis.Status, Is.EqualTo(FileAnalysisStatus.Completed));
        Assert.That(harness.Transaction.CommittedTransactionIds, Is.EqualTo(new[] { claim.TransactionId }));
        Assert.That(harness.Transaction.RolledBackTransactionIds, Is.EqualTo(new[] { completion.TransactionId }));
        Assert.That(harness.Saves.Select(x => x.TransactionId),
            Is.EqualTo(new[] { claim.TransactionId, completion.TransactionId }));
        Assert.That(harness.PointerAdvances.Single().TransactionId, Is.EqualTo(completion.TransactionId));
        Assert.That(harness.TagAdds.Single().TransactionId, Is.EqualTo(completion.TransactionId));
        Assert.That(harness.FileUpdates.Single().TransactionId, Is.EqualTo(completion.TransactionId));
        Assert.That(harness.AnalysisAdds.Single().TransactionId, Is.EqualTo(completion.TransactionId));
        Assert.That(harness.PlannedEvents.Single().TransactionId, Is.EqualTo(completion.TransactionId));
        Assert.That(harness.OutcomeEvents.Single().TransactionId, Is.EqualTo(completion.TransactionId));
        Assert.That(harness.RolledBackCalls, Does.Contain("analysis.advance-pointer"));
        Assert.That(harness.RolledBackCalls, Does.Contain("file-tag.add"));
        Assert.That(harness.RolledBackCalls, Does.Contain("file.update"));
        Assert.That(harness.RolledBackCalls, Does.Contain("analysis.add"));
        Assert.That(harness.RolledBackCalls, Does.Contain("analysis.event-planned"));
        Assert.That(harness.RolledBackCalls, Does.Contain("analysis.event-outcome"));
        Assert.That(harness.CommittedCalls.Count(call => call == "analysis.update"), Is.EqualTo(1));
        Assert.That(harness.Transaction.CommitCount, Is.EqualTo(1));
        Assert.That(harness.Transaction.RollbackCount, Is.EqualTo(1));
    }

    [TestCaseSource(nameof(LateAfterConflictCases))]
    public async Task ExecuteAsync_ShouldDiscardResultAfterConflictWhenLatestExecutionIsNoLongerOwned(
        bool processorFails,
        FileAnalysisStatus latestStatus,
        string? latestError)
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File();
        var analysis = Pending(FileAnalysisType.MalwareScan, file);
        var owned = OwnedProcessing(analysis, file);
        var latest = FileAnalysisTestData.Analysis(
            id: analysis.Id, file: file, status: latestStatus, publicId: analysis.PublicId,
            sequence: analysis.ExecutionSequence, attempt: owned.Attempt, jobId: PublicId(800_999),
            createdAt: analysis.CreatedAt, startedAt: owned.StartedAt, errorCode: latestError);
        harness.Seed(analysis, file);
        harness.ScriptAnalysisReads(analysis, owned, latest);
        if (processorFails)
        {
            harness.MalwareResults.Enqueue(Result.Fail<MalwareScanResult>(
                FileAnalysisTestData.Error(FileAnalysisTestData.Timeout)));
        }
        else
        {
            harness.MalwareResults.Enqueue(Result.Ok(new MalwareScanResult(MalwareScanVerdict.Passed)));
        }

        harness.SaveOutcomes.Enqueue(null);
        harness.SaveOutcomes.Enqueue(FileAnalysisTestData.Error(ErrorCodes.Common.PreconditionFailed));

        var result = await harness.Execute.ExecuteAsync(Command(analysis));

        var dto = FileAnalysisTestData.Success(result);
        Assert.That(dto.Status, Is.EqualTo(latest.Status));
        Assert.That(dto.ErrorCode, Is.EqualTo(latest.ErrorCode));
        Assert.That(dto.RetryScheduled, Is.False);
        Assert.That(harness.ScanCalls, Has.Count.EqualTo(1));
        Assert.That(harness.AnalysisUpdates, Has.Count.EqualTo(2));
        Assert.That(harness.Transaction.RolledBackTransactionIds,
            Does.Contain(harness.AnalysisUpdates.Last().TransactionId));
        Assert.That(harness.Transaction.CommitCount, Is.EqualTo(1));
        Assert.That(harness.Transaction.RollbackCount, Is.EqualTo(1));
        Assert.That(harness.Saves, Has.Count.EqualTo(2));
        Assert.That(harness.CommittedCalls.Count(call => call == "analysis.update"), Is.EqualTo(1));
        Assert.That(harness.CommittedCalls.Where(call => call is "file.update" or "analysis.event-outcome"
            or "analysis.add" or "analysis.event-planned"), Is.Empty);
    }

    [TestCaseSource(nameof(NonThumbnailPreviewCases))]
    public async Task ExecuteAsync_ShouldApplyFirstMetadataTagWithoutPlanningThumbnail(string previewKind)
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File(version: 4, mimeType: "application/octet-stream");
        var analysis = Pending(FileAnalysisType.Metadata, file);
        harness.Seed(analysis, file);
        harness.KeyedAutoTag = FileAnalysisTestData.AutoTag();
        harness.PreviewKind = previewKind;
        harness.MetadataResults.Enqueue(Result.Ok(
            new MetadataExtractionResult("image", "png", "image/png", 0.9)));

        var result = await harness.Execute.ExecuteAsync(Command(analysis));

        var dto = FileAnalysisTestData.Success(result);
        var completion = harness.AnalysisUpdates.Last();
        Assert.That(completion.Analysis.Status, Is.EqualTo(FileAnalysisStatus.Completed));
        var pointer = harness.PointerAdvances.Single();
        Assert.That(pointer.Analysis.PublicId, Is.EqualTo(analysis.PublicId));
        Assert.That(pointer.TransactionId, Is.EqualTo(completion.TransactionId));
        var tag = harness.TagAdds.Single();
        Assert.That(tag.Link.TagId, Is.EqualTo(harness.KeyedAutoTag.Id));
        Assert.That(tag.TransactionId, Is.EqualTo(completion.TransactionId));
        Assert.That(harness.TagEvents.Single().TransactionId, Is.EqualTo(completion.TransactionId));
        var fileUpdate = harness.FileUpdates.Single();
        Assert.That(fileUpdate.ExpectedVersion, Is.EqualTo(4));
        Assert.That(fileUpdate.File.Version, Is.EqualTo(5));
        Assert.That(fileUpdate.File.UpdatedAt, Is.EqualTo(FileAnalysisTestData.Now));
        Assert.That(fileUpdate.File.MimeType, Is.EqualTo(file.MimeType));
        Assert.That(fileUpdate.TransactionId, Is.EqualTo(completion.TransactionId));
        Assert.That(harness.AnalysisAdds, Is.Empty);
        Assert.That(harness.PlannedEvents, Is.Empty);
        Assert.That(harness.OutcomeEvents.Single().TransactionId, Is.EqualTo(completion.TransactionId));
        Assert.That(harness.Transaction.CommittedTransactionIds, Does.Contain(completion.TransactionId));
        Assert.That(dto.Status, Is.EqualTo(FileAnalysisStatus.Completed));
    }

    [TestCase(TestName = "FA-02-27 ExecuteAsync_ShouldReturnPreconditionFailedAfterApplicationRetriesAreExhausted")]
    public async Task ExecuteAsync_ShouldReturnPreconditionFailedAfterApplicationRetriesAreExhausted()
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File();
        var analysis = Pending(FileAnalysisType.MalwareScan, file);
        harness.Seed(analysis, file);
        harness.ScriptAnalysisReads(
            analysis,
            OwnedProcessing(analysis, file),
            OwnedProcessing(analysis, file),
            OwnedProcessing(analysis, file));
        harness.MalwareResults.Enqueue(Result.Ok(new MalwareScanResult(MalwareScanVerdict.Passed)));
        harness.SaveOutcomes.Enqueue(null);
        harness.SaveOutcomes.Enqueue(FileAnalysisTestData.Error(ErrorCodes.Common.PreconditionFailed));
        harness.SaveOutcomes.Enqueue(FileAnalysisTestData.Error(ErrorCodes.Common.PreconditionFailed));
        harness.SaveOutcomes.Enqueue(FileAnalysisTestData.Error(ErrorCodes.Common.PreconditionFailed));

        var result = await harness.Execute.ExecuteAsync(Command(analysis));

        FileAnalysisTestData.Failure(result, ErrorCodes.Common.PreconditionFailed);
        Assert.That(harness.ScanCalls, Has.Count.EqualTo(1));
        Assert.That(harness.AnalysisUpdates, Has.Count.EqualTo(4));
        Assert.That(harness.AnalysisUpdates.First().Analysis.Status, Is.EqualTo(FileAnalysisStatus.Processing));
        Assert.That(harness.AnalysisUpdates.Skip(1).Select(item => item.Analysis.Status),
            Is.All.EqualTo(FileAnalysisStatus.Completed));
        Assert.That(harness.Transaction.CommittedTransactionIds,
            Is.EqualTo(new[] { harness.AnalysisUpdates.First().TransactionId }));
        Assert.That(harness.Transaction.CommitCount, Is.EqualTo(1));
        Assert.That(harness.Transaction.RollbackCount, Is.EqualTo(3));
        Assert.That(harness.Saves, Has.Count.EqualTo(4));
        Assert.That(harness.CommittedCalls.Count(call => call == "analysis.update"), Is.EqualTo(1));
        Assert.That(harness.CommittedCalls.Where(call => call is "file.update" or "analysis.event-outcome"
            or "analysis.add" or "analysis.event-planned"), Is.Empty);
    }

    [TestCaseSource(nameof(TerminalMalwareFailureCases))]
    public async Task ExecuteAsync_ShouldFailPendingFileScanForTerminalMalwareFailure(
        string errorCode,
        bool invalidScannerResult)
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File(version: 6);
        var analysis = Pending(FileAnalysisType.MalwareScan, file, attempt: 1);
        harness.Seed(analysis, file);
        if (invalidScannerResult)
        {
            harness.MalwareResults.Enqueue(Result.Ok(new MalwareScanResult((MalwareScanVerdict)999)));
        }
        else
        {
            harness.MalwareResults.Enqueue(Result.Fail<MalwareScanResult>(FileAnalysisTestData.Error(errorCode)));
        }

        var result = await harness.Execute.ExecuteAsync(Command(analysis));

        var dto = FileAnalysisTestData.Success(result);
        var failure = harness.AnalysisUpdates.Last();
        Assert.That(failure.Analysis.Status, Is.EqualTo(FileAnalysisStatus.Failed));
        Assert.That(failure.Analysis.ErrorCode, Is.EqualTo(errorCode));
        var fileUpdate = harness.FileUpdates.Single();
        Assert.That(fileUpdate.ExpectedVersion, Is.EqualTo(6));
        Assert.That(fileUpdate.File.ScanStatus, Is.EqualTo(FileScanStatus.Failed));
        Assert.That(fileUpdate.File.Version, Is.EqualTo(7));
        Assert.That(fileUpdate.File.UpdatedAt, Is.EqualTo(FileAnalysisTestData.Now));
        Assert.That(fileUpdate.TransactionId, Is.EqualTo(failure.TransactionId));
        Assert.That(harness.ScanEvents.Single().Status, Is.EqualTo(FileScanStatus.Failed));
        Assert.That(harness.Detections, Is.Empty);
        Assert.That(harness.ScanEvents.Single().TransactionId, Is.EqualTo(failure.TransactionId));
        harness.AssertFailedOutcomeInTransaction(analysis.PublicId, errorCode, failure.TransactionId);
        Assert.That(harness.AnalysisAdds, Is.Empty);
        Assert.That(harness.PlannedEvents, Is.Empty);
        Assert.That(harness.Transaction.CommitCount, Is.EqualTo(2));
        Assert.That(dto.Status, Is.EqualTo(FileAnalysisStatus.Failed));
        Assert.That(dto.ErrorCode, Is.EqualTo(errorCode));
        Assert.That(dto.OriginalErrorCode, Is.EqualTo(errorCode));
        Assert.That(dto.RetryScheduled, Is.False);
    }

    [TestCase(TestName = "FA-02-29 ExecuteAsync_ShouldCreateAndAttachSystemTag")]
    public async Task ExecuteAsync_ShouldCreateAndAttachSystemTag()
    {
        const long savedTagId = 9_412;
        const string color = "#2A6FA8";
        var harness = new FileAnalysisTestHarness { NextSavedTagId = savedTagId, AutoTagColor = color };
        var file = FileAnalysisTestData.File(version: 4);
        var analysis = SeedFirstImageMetadataResult(harness, file);

        var result = await harness.Execute.ExecuteAsync(Command(analysis));

        var transactionId = AssertCommittedMetadataResult(harness, analysis, result);
        Assert.That(harness.AutoTagReads, Is.EqualTo(new[]
        {
            new RecordedAutoTagRead(AutoTagLookup.Key, file.SpaceId, "magika:image", transactionId),
            new RecordedAutoTagRead(AutoTagLookup.ActiveName, file.SpaceId, "IMAGE", transactionId),
            new RecordedAutoTagRead(AutoTagLookup.Key, file.SpaceId, "magika:image", transactionId),
        }));
        Assert.That(harness.ColorSelections, Is.EqualTo(new[] { "image" }));
        var created = harness.TagCreates.Single();
        Assert.That(created.TransactionId, Is.EqualTo(transactionId));
        Assert.That(created.Tag.SpaceId, Is.EqualTo(file.SpaceId));
        Assert.That(created.Tag.CreatedByUserId, Is.Null);
        Assert.That(created.Tag.AutoTagKey, Is.EqualTo("magika:image"));
        Assert.That(created.Tag.Name, Is.EqualTo("image"));
        Assert.That(created.Tag.Color, Is.EqualTo(color));
        Assert.That(created.Tag.Status, Is.EqualTo(TagStatus.Active));
        Assert.That(created.Tag.Version, Is.EqualTo(1));
        Assert.That(harness.TagCreatedEvents, Is.EqualTo(new[]
        {
            new RecordedTagCreatedEvent(created.Tag.PublicId, transactionId),
        }));
        AssertAutoTagAttached(harness, file, savedTagId, transactionId);
        Assert.That(harness.TagUpdates, Is.Empty);
        Assert.That(harness.Saves.Select(save => save.TransactionId),
            Is.EqualTo(new[] { transactionId, transactionId }));
        Assert.That(harness.Saves[0].TagCreates, Is.EqualTo(1));
        Assert.That(harness.Saves[0].TagCreatedEvents, Is.EqualTo(1));
        Assert.That(harness.CommittedCalls.Where(call => call is "auto-tag.read-key" or "auto-tag.read-name"
            or "auto-tag.select-color" or "tag.add" or "save" or "file-tag.add"), Is.EqualTo(new[]
        {
            "auto-tag.read-key", "auto-tag.read-name", "auto-tag.select-color", "tag.add", "save",
            "auto-tag.read-key", "file-tag.add", "save",
        }));
        Assert.That(harness.Transaction.CommittedTransactionIds, Is.EqualTo(new[] { transactionId }));
    }

    [TestCase(TestName = "FA-02-30 ExecuteAsync_ShouldAssignAutoTagKeyAndAttachExistingTag")]
    public async Task ExecuteAsync_ShouldAssignAutoTagKeyAndAttachExistingTag()
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File();
        var existingTag = SameNameImageTag(file, autoTagKey: null);
        harness.SameNameTag = existingTag;
        var analysis = SeedFirstImageMetadataResult(harness, file);

        var result = await harness.Execute.ExecuteAsync(Command(analysis));

        var transactionId = AssertCommittedMetadataResult(harness, analysis, result);
        var updated = harness.TagUpdates.Single();
        Assert.That(updated.TransactionId, Is.EqualTo(transactionId));
        Assert.That(updated.ExpectedVersion, Is.EqualTo(3));
        Assert.That(updated.Tag.Id, Is.EqualTo(existingTag.Id));
        Assert.That(updated.Tag.PublicId, Is.EqualTo(existingTag.PublicId));
        Assert.That(updated.Tag.AutoTagKey, Is.EqualTo("magika:image"));
        Assert.That(updated.Tag.Name, Is.EqualTo(existingTag.Name));
        Assert.That(updated.Tag.Color, Is.EqualTo(existingTag.Color));
        Assert.That(updated.Tag.CreatedByUserId, Is.EqualTo(existingTag.CreatedByUserId));
        Assert.That(updated.Tag.Version, Is.EqualTo(existingTag.Version));
        Assert.That(updated.Tag.UpdatedAt, Is.EqualTo(existingTag.UpdatedAt));
        AssertAutoTagAttached(harness, file, existingTag.Id, transactionId);
        Assert.That(harness.Saves.Any(save => save.TransactionId == transactionId && save.TagUpdates == 1), Is.True);
        Assert.That(harness.TagCreates, Is.Empty);
        Assert.That(harness.TagCreatedEvents, Is.Empty);
        Assert.That(harness.ColorSelections, Is.Empty);
    }

    [TestCase(TestName = "FA-02-31 ExecuteAsync_ShouldPreserveSameNameTagWithDifferentAutoTagKey")]
    public async Task ExecuteAsync_ShouldPreserveSameNameTagWithDifferentAutoTagKey()
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File();
        harness.SameNameTag = SameNameImageTag(file, "magika:document");
        var analysis = SeedFirstImageMetadataResult(harness, file);

        var result = await harness.Execute.ExecuteAsync(Command(analysis));

        var transactionId = AssertCommittedMetadataResult(harness, analysis, result);
        Assert.That(harness.AutoTagReads, Is.EqualTo(new[]
        {
            new RecordedAutoTagRead(AutoTagLookup.Key, file.SpaceId, "magika:image", transactionId),
            new RecordedAutoTagRead(AutoTagLookup.ActiveName, file.SpaceId, "IMAGE", transactionId),
        }));
        AssertNoAutoTagWrites(harness);
    }

    [TestCase(TestName = "FA-02-32 ExecuteAsync_ShouldRespectDeletedTagWithAutoTagKey")]
    public async Task ExecuteAsync_ShouldRespectDeletedTagWithAutoTagKey()
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File();
        var deletedTag = FileAnalysisTestData.AutoTag(file.SpaceId);
        Assert.That(deletedTag.Delete(FileAnalysisTestData.Now.AddHours(-2)).IsSuccess, Is.True);
        harness.KeyedAutoTag = deletedTag;
        harness.SameNameTag = SameNameImageTag(file, autoTagKey: null);
        var analysis = SeedFirstImageMetadataResult(harness, file);

        var result = await harness.Execute.ExecuteAsync(Command(analysis));

        var transactionId = AssertCommittedMetadataResult(harness, analysis, result);
        Assert.That(harness.AutoTagReads, Is.EqualTo(new[]
        {
            new RecordedAutoTagRead(AutoTagLookup.Key, file.SpaceId, "magika:image", transactionId),
        }));
        AssertNoAutoTagWrites(harness);
    }

    [TestCase(TestName = "FA-02-33 ExecuteAsync_ShouldPreserveTagLinkAlreadyAddedByUser")]
    public async Task ExecuteAsync_ShouldPreserveTagLinkAlreadyAddedByUser()
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File();
        var tag = FileAnalysisTestData.AutoTag(file.SpaceId);
        harness.KeyedAutoTag = tag;
        harness.ExistingFileTags.Add(ExistingFileTag(file, id: 1, tagId: tag.Id));
        var analysis = SeedFirstImageMetadataResult(harness, file);

        var result = await harness.Execute.ExecuteAsync(Command(analysis));

        AssertCommittedMetadataResult(harness, analysis, result);
        Assert.That(harness.FileTagReads, Does.Contain(file.Id));
        AssertNoAutoTagWrites(harness);
        var storedFile = FileAnalysisTestData.Success(await harness.FindByIdAsync(file.Id))!.File;
        Assert.That(storedFile.Version, Is.EqualTo(file.Version));
        Assert.That(storedFile.UpdatedAt, Is.EqualTo(file.UpdatedAt));
    }

    [TestCase(TestName = "FA-02-34 ExecuteAsync_ShouldCreateAndAttachSystemTagAsTwentyFirstTag")]
    public async Task ExecuteAsync_ShouldCreateAndAttachSystemTagAsTwentyFirstTag()
    {
        const long savedTagId = 9_413;
        var harness = new FileAnalysisTestHarness { NextSavedTagId = savedTagId };
        var file = FileAnalysisTestData.File();
        harness.ExistingFileTags.AddRange(Enumerable.Range(1, 20)
            .Select(index => ExistingFileTag(file, index, tagId: 1_000 + index)));
        var analysis = SeedFirstImageMetadataResult(harness, file);

        var result = await harness.Execute.ExecuteAsync(Command(analysis));

        var transactionId = AssertCommittedMetadataResult(harness, analysis, result);
        var created = harness.TagCreates.Single();
        Assert.That(created.TransactionId, Is.EqualTo(transactionId));
        Assert.That(created.Tag.AutoTagKey, Is.EqualTo("magika:image"));
        Assert.That(harness.TagCreatedEvents, Is.EqualTo(new[]
        {
            new RecordedTagCreatedEvent(created.Tag.PublicId, transactionId),
        }));
        AssertAutoTagAttached(harness, file, savedTagId, transactionId);
        var tagIds = harness.ExistingFileTags.Select(link => link.TagId)
            .Concat(harness.TagAdds.Select(add => add.Link.TagId)).ToArray();
        Assert.That(tagIds, Has.Length.EqualTo(21));
        Assert.That(tagIds, Is.Unique);
    }

    [TestCase(TestName = "FA-02-35 ExecuteAsync_ShouldAttachTwentyFirstTag")]
    public async Task ExecuteAsync_ShouldAttachTwentyFirstTag()
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File();
        var tag = FileAnalysisTestData.AutoTag(file.SpaceId);
        harness.KeyedAutoTag = tag;
        harness.ExistingFileTags.AddRange(Enumerable.Range(1, 20)
            .Select(index => ExistingFileTag(file, index, tagId: 1_000 + index)));
        var analysis = SeedFirstImageMetadataResult(harness, file);

        var result = await harness.Execute.ExecuteAsync(Command(analysis));

        var transactionId = AssertCommittedMetadataResult(harness, analysis, result);
        AssertAutoTagAttached(harness, file, tag.Id, transactionId);
        Assert.That(harness.TagCreates, Is.Empty);
        var tagIds = harness.ExistingFileTags.Select(link => link.TagId)
            .Concat(harness.TagAdds.Select(add => add.Link.TagId)).ToArray();
        Assert.That(tagIds, Has.Length.EqualTo(21));
        Assert.That(tagIds, Is.Unique);
    }

    [TestCase(ErrorCodes.Tag.NameConflict,
        TestName = "FA-02-36 ExecuteAsync_ShouldAttachConcurrentlyCreatedTagAfterTagNameConflict")]
    [TestCase(ErrorCodes.Tag.AutoTagKeyConflict,
        TestName = "FA-02-36 ExecuteAsync_ShouldAttachConcurrentlyCreatedTagAfterAutoTagKeyConflict")]
    public async Task ExecuteAsync_ShouldAttachConcurrentlyCreatedTag(string conflictCode)
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File(version: 4);
        var concurrentTag = FileAnalysisTestData.AutoTag(file.SpaceId);
        harness.ScriptKeyedAutoTagReads(null, concurrentTag);
        harness.SaveOutcomes.Enqueue(FileAnalysisTestData.Error(conflictCode));
        var analysis = SeedFirstImageMetadataResult(harness, file);

        var result = await harness.Execute.ExecuteAsync(Command(analysis));

        Assert.That(FileAnalysisTestData.Success(result).Status, Is.EqualTo(FileAnalysisStatus.Completed));
        Assert.That(harness.MetadataCalls, Has.Count.EqualTo(1));
        var conflicted = harness.AnalysisUpdates.First().TransactionId;
        var committed = harness.AnalysisUpdates.Last().TransactionId;
        Assert.That(harness.Transaction.RolledBackTransactionIds, Is.EqualTo(new[] { conflicted }));
        Assert.That(harness.Transaction.CommittedTransactionIds, Is.EqualTo(new[] { committed }));
        Assert.That(harness.TagCreates.Select(create => create.TransactionId), Is.EqualTo(new[] { conflicted }));
        Assert.That(harness.TagCreatedEvents.Where(created => created.TransactionId == committed), Is.Empty);
        Assert.That(harness.AutoTagReads.Where(read => read.TransactionId == committed), Is.EqualTo(new[]
        {
            new RecordedAutoTagRead(AutoTagLookup.Key, file.SpaceId, "magika:image", committed),
        }));
        var added = harness.TagAdds.Single(add => add.TransactionId == committed);
        Assert.That(added.Link.TagId, Is.EqualTo(concurrentTag.Id));
        Assert.That(added.Link.CreatedByUserId, Is.Null);
        Assert.That(harness.TagEvents.Where(changed => changed.TransactionId == committed), Is.EqualTo(new[]
        {
            new RecordedTagEvent(file.PublicId, committed),
        }));
        var fileUpdate = harness.FileUpdates.Single(update => update.TransactionId == committed);
        Assert.That(fileUpdate.ExpectedVersion, Is.EqualTo(4));
        Assert.That(fileUpdate.File.Version, Is.EqualTo(5));
        Assert.That(harness.CommittedCalls, Does.Not.Contain("tag.add"));
        Assert.That(harness.CommittedCalls, Does.Not.Contain("tag.event-created"));
    }

    [TestCase(TestName = "FA-02-37 ExecuteAsync_ShouldKeepUserTagLinkAfterFileTagConflict")]
    public async Task ExecuteAsync_ShouldKeepUserTagLinkAfterFileTagConflict()
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File(version: 4);
        var tag = FileAnalysisTestData.AutoTag(file.SpaceId);
        harness.KeyedAutoTag = tag;
        harness.ScriptFileTagReads(
            file.Id, Array.Empty<FileTag>(), new[] { ExistingFileTag(file, id: 1, tagId: tag.Id) });
        harness.SaveOutcomes.Enqueue(FileAnalysisTestData.Error(ErrorCodes.Tag.FileTagConflict));
        var analysis = SeedFirstImageMetadataResult(harness, file);

        var result = await harness.Execute.ExecuteAsync(Command(analysis));

        Assert.That(FileAnalysisTestData.Success(result).Status, Is.EqualTo(FileAnalysisStatus.Completed));
        Assert.That(harness.MetadataCalls, Has.Count.EqualTo(1));
        var conflicted = harness.AnalysisUpdates.First().TransactionId;
        var committed = harness.AnalysisUpdates.Last().TransactionId;
        Assert.That(harness.Transaction.RolledBackTransactionIds, Is.EqualTo(new[] { conflicted }));
        Assert.That(harness.Transaction.CommittedTransactionIds, Is.EqualTo(new[] { committed }));
        Assert.That(harness.TagAdds.Select(add => add.TransactionId), Is.EqualTo(new[] { conflicted }));
        Assert.That(harness.PointerAdvances.Count(advance => advance.TransactionId == committed), Is.EqualTo(1));
        Assert.That(harness.OutcomeEvents.Count(outcome => outcome.TransactionId == committed), Is.EqualTo(1));
        Assert.That(harness.CommittedCalls, Does.Not.Contain("file-tag.add"));
        Assert.That(harness.CommittedCalls, Does.Not.Contain("file.event-tags-changed"));
        Assert.That(harness.CommittedCalls, Does.Not.Contain("file.update"));
    }

    [TestCaseSource(nameof(AppliedMetadataFallbackCases))]
    public async Task ExecuteAsync_ShouldGenerateThumbnailFromAppliedMetadata(
        string previewKind,
        FileAnalysisStatus latestMetadataStatus)
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File();
        var analysis = Pending(FileAnalysisType.Thumbnail, file);
        harness.Seed(analysis, file);
        harness.Seed(FileAnalysisTestData.Analysis(
            id: 490, file: file, type: FileAnalysisType.Metadata, status: FileAnalysisStatus.Partial, sequence: 1,
            resultJson: $$"""{"magikaGroup":"media","previewKind":"{{previewKind}}"}"""));
        harness.Seed(FileAnalysisTestData.Analysis(
            id: 491, file: file, type: FileAnalysisType.Metadata, status: latestMetadataStatus, sequence: 2));

        var result = await harness.Execute.ExecuteAsync(Command(analysis));

        Assert.That(FileAnalysisTestData.Success(result).Status, Is.EqualTo(FileAnalysisStatus.Completed));
        Assert.That(harness.ThumbnailCalls.Single().PreviewKind, Is.EqualTo(previewKind));
        Assert.That(harness.AppliedMetadataReads, Is.EqualTo(new[] { file.Id }));
        Assert.That(harness.LatestReads, Is.Empty);
        Assert.That(harness.FileTagReads, Is.Empty);
    }

    [TestCaseSource(nameof(UnsupportedAppliedMetadataCases))]
    public async Task ExecuteAsync_ShouldFailThumbnailWithoutSupportedAppliedKind(FileMetadataReadSnapshot? applied)
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File();
        var analysis = Pending(FileAnalysisType.Thumbnail, file);
        harness.Seed(analysis, file);
        harness.ScriptAppliedMetadataReads(Result.Ok(applied));

        var result = await harness.Execute.ExecuteAsync(Command(analysis));

        var dto = FileAnalysisTestData.Success(result);
        Assert.That((dto.Status, dto.ErrorCode), Is.EqualTo(((FileAnalysisStatus?)FileAnalysisStatus.Failed,
            FileAnalysisTestData.Unsupported)));
        Assert.That(harness.ThumbnailCalls, Is.Empty);
        harness.AssertFailedOutcomeInTransaction(
            analysis.PublicId, FileAnalysisTestData.Unsupported, harness.AnalysisUpdates.Last().TransactionId);
    }

    [TestCase(TestName = "FA-02-40 ExecuteAsync_ShouldPropagateAppliedMetadataReadFailure")]
    public async Task ExecuteAsync_ShouldPropagateAppliedMetadataReadFailure()
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File();
        var analysis = Pending(FileAnalysisType.Thumbnail, file);
        harness.Seed(analysis, file);
        harness.ScriptAppliedMetadataReads(Result.Fail<FileMetadataReadSnapshot?>(
            FileAnalysisTestData.Error(ErrorCodes.Common.DependencyUnavailable)));

        var result = await harness.Execute.ExecuteAsync(Command(analysis));

        FileAnalysisTestData.Failure(result, ErrorCodes.Common.DependencyUnavailable);
        Assert.That(harness.ThumbnailCalls, Is.Empty);
        // 점유만 남고 실행은 끝나지 않는다.
        Assert.That(harness.AnalysisUpdates.Single().Analysis.Status, Is.EqualTo(FileAnalysisStatus.Processing));
        Assert.That(harness.OutcomeEvents, Is.Empty);
    }

    [TestCaseSource(nameof(MaliciousConflictCases))]
    public async Task ExecuteAsync_ShouldAuditOnlyCommittedMaliciousTransition(
        FileScanStatus retryScanStatus,
        int expectedDetections)
    {
        var harness = new FileAnalysisTestHarness();
        var initialFile = FileAnalysisTestData.File(version: 4);
        var retryFile = FileAnalysisTestData.File(version: 5, scanStatus: retryScanStatus);
        var analysis = Pending(FileAnalysisType.MalwareScan, initialFile);
        harness.Seed(analysis, initialFile);
        harness.ScriptFileReads(
            initialFile.Id,
            FileAnalysisTestData.Access(initialFile),
            FileAnalysisTestData.Access(initialFile),
            FileAnalysisTestData.Access(retryFile));
        harness.MalwareResults.Enqueue(Result.Ok(new MalwareScanResult(MalwareScanVerdict.Malicious)));
        harness.SaveOutcomes.Enqueue(null);
        harness.SaveOutcomes.Enqueue(FileAnalysisTestData.Error(ErrorCodes.Common.PreconditionFailed));

        FileAnalysisTestData.Success(await harness.Execute.ExecuteAsync(Command(analysis)));
        FileAnalysisTestData.Success(await harness.Execute.ExecuteAsync(Command(analysis)));

        Assert.That(harness.ScanCalls, Has.Count.EqualTo(1));
        var committed = harness.Detections
            .Where(item => harness.Transaction.CommittedTransactionIds.Contains(item.TransactionId)).ToArray();
        Assert.That(committed, Has.Length.EqualTo(expectedDetections));
        Assert.That(harness.CommittedCalls.Count(call => call == "file.update"), Is.EqualTo(expectedDetections));
        if (expectedDetections == 1)
        {
            Assert.That(committed.Single(),
                Is.EqualTo(Detection(retryFile, analysis, harness.FileUpdates.Last().TransactionId)));
        }

        Assert.That(harness.AuditAlerts, Is.Empty);
    }

    [TestCase(true, TestName = "FA-02-42 ExecuteAsync_ShouldRollbackVerdictWhenDetectionAuditRegistrationFails")]
    [TestCase(false, TestName = "FA-02-42 ExecuteAsync_ShouldRollbackVerdictWhenDetectionAuditSaveFails")]
    public async Task ExecuteAsync_ShouldRollbackVerdictWhenDetectionAuditFails(bool registrationFails)
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File();
        var analysis = Pending(FileAnalysisType.MalwareScan, file);
        harness.Seed(analysis, file);
        harness.MalwareResults.Enqueue(Result.Ok(new MalwareScanResult(MalwareScanVerdict.Malicious)));
        var failure = FileAnalysisTestData.Error(ErrorCodes.Common.DependencyUnavailable);
        if (registrationFails)
        {
            harness.AuditFailure = failure;
        }
        else
        {
            harness.SaveOutcomes.Enqueue(null);
            harness.SaveOutcomes.Enqueue(failure);
        }

        var result = await harness.Execute.ExecuteAsync(Command(analysis));

        FileAnalysisTestData.Failure(result, ErrorCodes.Common.DependencyUnavailable);
        var claim = harness.AnalysisUpdates.First();
        var completion = harness.AnalysisUpdates.Last();
        Assert.That(harness.Transaction.CommittedTransactionIds, Is.EqualTo(new[] { claim.TransactionId }));
        Assert.That(harness.Transaction.RolledBackTransactionIds, Is.EqualTo(new[] { completion.TransactionId }));
        Assert.That(harness.FileUpdates.Single().TransactionId, Is.EqualTo(completion.TransactionId));
        Assert.That(harness.OutcomeEvents.Single().TransactionId, Is.EqualTo(completion.TransactionId));
        Assert.That(harness.Detections.Single().TransactionId, Is.EqualTo(completion.TransactionId));
        Assert.That(harness.AuditAlerts, Is.EqualTo(new[]
        {
            new RecordedAuditAlert(FileAnalysisAuditKind.MalwareDetection, file.PublicId, analysis.PublicId,
                ErrorCodes.Common.DependencyUnavailable),
        }));
    }

    [TestCase(TestName = "FA-02-43 ExecuteAsync_ShouldRebuildVerdictWhenTheRetryCallbackIsReplayed")]
    public async Task ExecuteAsync_ShouldRebuildVerdictWhenTheRetryCallbackIsReplayed()
    {
        var (harness, file, analysis) = RunningMaliciousScan();
        harness.SaveOutcomes.Enqueue(FileAnalysisTestData.Error(ErrorCodes.Common.PreconditionFailed));
        harness.Transaction.FaultAt = (2, TransactionFault.RollbackAndReplay);

        var result = FileAnalysisTestData.Success(await harness.Execute.ExecuteAsync(Command(analysis)));

        Assert.That(result.Status, Is.EqualTo(FileAnalysisStatus.Completed));
        Assert.That((await harness.ReadAsync(analysis.PublicId)).Value!.Analysis.Status, Is.EqualTo(result.Status));
        Assert.That(harness.ScanCalls, Has.Count.EqualTo(1));
        Assert.That(harness.Transaction.RollbackCount, Is.EqualTo(2));
        var committed = harness.Transaction.CommittedTransactionIds.Single();
        Assert.That(harness.FileUpdates.Single(item => item.TransactionId == committed).File.ScanStatus,
            Is.EqualTo(FileScanStatus.Malicious));
        Assert.That(harness.Detections.Where(item => item.TransactionId == committed),
            Is.EqualTo(new[] { Detection(file, analysis, committed) }));
        Assert.That(harness.CommittedCalls.Count(call => call == "analysis.event-outcome"), Is.EqualTo(1));
        Assert.That(harness.AuditAlerts, Is.Empty);
        Assert.That(harness.UnconfirmedCommits, Is.Empty);
    }

    [TestCase(TestName = "FA-02-44 ExecuteAsync_ShouldForgetRolledBackAuditWhenRetryCannotBegin")]
    public async Task ExecuteAsync_ShouldForgetRolledBackAuditWhenRetryCannotBegin()
    {
        var (harness, _, analysis) = RunningMaliciousScan();
        harness.SaveOutcomes.Enqueue(FileAnalysisTestData.Error(ErrorCodes.Common.PreconditionFailed));
        harness.Transaction.FaultAt = (2, TransactionFault.BeginUnavailable);

        var result = await harness.Execute.ExecuteAsync(Command(analysis));

        FileAnalysisTestData.Failure(result, ErrorCodes.Common.DependencyUnavailable);
        Assert.That(harness.Detections.Single().TransactionId, Is.EqualTo(harness.Transaction.RolledBackTransactionIds.Single()));
        Assert.That(harness.Transaction.CommitCount, Is.Zero);
        Assert.That(harness.AuditAlerts, Is.Empty);
        Assert.That(harness.UnconfirmedCommits, Is.Empty);
    }

    [TestCase(false, TestName = "FA-02-45 ExecuteAsync_ShouldReportUnconfirmedCommitOnLostResponse")]
    [TestCase(true, TestName = "FA-02-45 ExecuteAsync_ShouldReportUnconfirmedCommitOnException")]
    public async Task ExecuteAsync_ShouldReportUnconfirmedCommitWhenAcknowledgementIsLost(bool throws)
    {
        var (harness, file, analysis) = RunningMaliciousScan();
        harness.Transaction.FaultAt = (1, throws ? TransactionFault.ThrowAfterCommit : TransactionFault.CommitResponseLost);

        if (throws)
        {
            Assert.ThrowsAsync<TimeoutException>(async () => await harness.Execute.ExecuteAsync(Command(analysis)));
        }
        else
        {
            var result = await harness.Execute.ExecuteAsync(Command(analysis));
            FileAnalysisTestData.Failure(result, ErrorCodes.Common.DependencyUnavailable);
        }

        FileAnalysisTestData.Success(await harness.Execute.ExecuteAsync(Command(analysis)));
        Assert.That(harness.ScanCalls, Has.Count.EqualTo(1));
        Assert.That(harness.Detections.Single().TransactionId, Is.EqualTo(harness.Transaction.CommittedTransactionIds.Single()));
        Assert.That(harness.AuditAlerts, Is.Empty);
        Assert.That(harness.UnconfirmedCommits, Is.EqualTo(new[]
        {
            new RecordedAuditAlert(FileAnalysisAuditKind.MalwareDetection, file.PublicId, analysis.PublicId,
                throws ? nameof(TimeoutException) : ErrorCodes.Common.DependencyUnavailable),
        }));
    }

    private static (FileAnalysisTestHarness Harness, ContentFile File, FileAnalysis Analysis) RunningMaliciousScan()
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File();
        var analysis = Processing(FileAnalysisType.MalwareScan, file);
        harness.Seed(analysis, file);
        harness.MalwareResults.Enqueue(Result.Ok(new MalwareScanResult(MalwareScanVerdict.Malicious)));
        return (harness, file, analysis);
    }

    private static RecordedDetection Detection(ContentFile file, FileAnalysis analysis, int transactionId) =>
        new(new FileMalwareDetectionAudit(
            file.PublicId, PublicId(300_000 + file.MountId), analysis.PublicId, file.SpaceId, PublicId(file.SpaceId),
            FileAnalysisTestData.Now), transactionId);

    private static FileAnalysis SeedFirstImageMetadataResult(FileAnalysisTestHarness harness, ContentFile file)
    {
        var analysis = Processing(FileAnalysisType.Metadata, file);
        harness.Seed(analysis, file);
        harness.PointerOutcomes.Enqueue(new FileAnalysisResultPointerUpdate(true, true));
        harness.PreviewKind = null;
        harness.MetadataResults.Enqueue(Result.Ok(new MetadataExtractionResult("image", "png", "image/png", 0.9)));
        return analysis;
    }

    private static Tag SameNameImageTag(ContentFile file, string? autoTagKey) =>
        Tag.Reconstitute(
            302, PublicId(700_302), file.SpaceId, file.CreatedByUserId, autoTagKey, "Image", "IMAGE",
            "#112233", TagStatus.Active, 3, FileAnalysisTestData.Now.AddDays(-2),
            FileAnalysisTestData.Now.AddDays(-1), deletedAt: null);

    private static FileTag ExistingFileTag(ContentFile file, long id, long tagId) =>
        FileTag.Reconstitute(
            id, file.SpaceId, file.MountId, file.Id, tagId, file.CreatedByUserId, file.CreatedAt.AddMinutes(1),
            deletedAt: null);

    private static int AssertCommittedMetadataResult(
        FileAnalysisTestHarness harness,
        FileAnalysis analysis,
        Result<ExecuteFileAnalysisResultDto> result)
    {
        Assert.That(FileAnalysisTestData.Success(result).Status, Is.EqualTo(FileAnalysisStatus.Completed));
        var completion = harness.AnalysisUpdates.Single();
        var transactionId = completion.TransactionId;
        Assert.That(completion.Analysis.PublicId, Is.EqualTo(analysis.PublicId));
        Assert.That(completion.Analysis.Status, Is.EqualTo(FileAnalysisStatus.Completed));
        var pointer = harness.PointerAdvances.Single();
        Assert.That(pointer.Analysis.PublicId, Is.EqualTo(analysis.PublicId));
        Assert.That(pointer.TransactionId, Is.EqualTo(transactionId));
        Assert.That(harness.OutcomeEvents, Is.EqualTo(new[]
        {
            new RecordedOutcomeEvent(analysis.PublicId, FileAnalysisType.Metadata, FileAnalysisStatus.Completed,
                null, transactionId),
        }));
        Assert.That(harness.Saves.Any(save => save.TransactionId == transactionId
            && save.AnalysisUpdates == 1 && save.OutcomeEvents == 1), Is.True);
        Assert.That(harness.Transaction.CommittedTransactionIds, Does.Contain(transactionId));
        return transactionId;
    }

    private static void AssertAutoTagAttached(
        FileAnalysisTestHarness harness,
        ContentFile file,
        long tagId,
        int transactionId)
    {
        var added = harness.TagAdds.Single();
        Assert.That(added.Link.TagId, Is.EqualTo(tagId));
        Assert.That(added.Link.FileId, Is.EqualTo(file.Id));
        Assert.That(added.Link.CreatedByUserId, Is.Null);
        Assert.That(added.TransactionId, Is.EqualTo(transactionId));
        Assert.That(harness.TagEvents, Is.EqualTo(new[] { new RecordedTagEvent(file.PublicId, transactionId) }));
        var fileUpdate = harness.FileUpdates.Single();
        Assert.That(fileUpdate.File.Id, Is.EqualTo(file.Id));
        Assert.That(fileUpdate.ExpectedVersion, Is.EqualTo(file.Version));
        Assert.That(fileUpdate.File.Version, Is.EqualTo(file.Version + 1));
        Assert.That(fileUpdate.File.UpdatedAt, Is.EqualTo(FileAnalysisTestData.Now));
        Assert.That(fileUpdate.TransactionId, Is.EqualTo(transactionId));
        Assert.That(harness.Saves.Any(save => save.TransactionId == transactionId
            && save.TagAdds == 1 && save.TagEvents == 1 && save.FileUpdates == 1), Is.True);
    }

    private static void AssertNoAutoTagWrites(FileAnalysisTestHarness harness)
    {
        Assert.That(harness.TagCreates, Is.Empty);
        Assert.That(harness.TagUpdates, Is.Empty);
        Assert.That(harness.TagCreatedEvents, Is.Empty);
        Assert.That(harness.TagAdds, Is.Empty);
        Assert.That(harness.TagEvents, Is.Empty);
        Assert.That(harness.FileUpdates, Is.Empty);
    }

    private static FileAnalysis Pending(
        FileAnalysisType type,
        ContentFile file,
        int attempt = 0,
        int sequence = 1) =>
        FileAnalysisTestData.Analysis(
            file: file, type: type, status: FileAnalysisStatus.Pending,
            attempt: attempt, sequence: sequence, jobId: null);

    private static FileAnalysis Processing(
        FileAnalysisType type,
        ContentFile file,
        int attempt = 1,
        int sequence = 1,
        DateTimeOffset? startedAt = null) =>
        FileAnalysisTestData.Analysis(
            file: file, type: type, status: FileAnalysisStatus.Processing,
            attempt: attempt, sequence: sequence, jobId: FileAnalysisTestData.JobId,
            startedAt: startedAt ?? FileAnalysisTestData.Now.AddMinutes(-1));

    /// <summary>테스트의 Job이 대기 중인 실행을 점유한 직후의 상태다.</summary>
    private static FileAnalysis OwnedProcessing(FileAnalysis analysis, ContentFile file) =>
        FileAnalysisTestData.Analysis(
            id: analysis.Id, type: analysis.AnalysisType, status: FileAnalysisStatus.Processing, file: file,
            publicId: analysis.PublicId, sequence: analysis.ExecutionSequence, attempt: analysis.Attempt + 1,
            jobId: FileAnalysisTestData.JobId, createdAt: analysis.CreatedAt, startedAt: FileAnalysisTestData.Now,
            schemaVersion: analysis.SchemaVersion, provider: analysis.Provider, modelVersion: analysis.ModelVersion);

    private static ExecuteFileAnalysisCommand Command(FileAnalysis analysis) =>
        new(analysis.PublicId, FileAnalysisTestData.JobId, analysis.AnalysisType);

    private static void SeedThumbnailPrerequisite(FileAnalysisTestHarness harness, ContentFile file)
    {
        var metadata = FileAnalysisTestData.Analysis(
            id: 490, file: file, type: FileAnalysisType.Metadata,
            status: FileAnalysisStatus.Completed, sequence: 1);
        harness.Seed(metadata);
    }

    private static void AssertProcessingCalls(FileAnalysisTestHarness harness, int expected)
    {
        Assert.That(harness.ScanCalls.Count + harness.MetadataCalls.Count + harness.ThumbnailCalls.Count,
            Is.EqualTo(expected));
    }

    private static IEnumerable<TestCaseData> InvalidCommands()
    {
        foreach (var (id, index) in FileAnalysisTestData.InvalidPublicIds().Select((id, index) => (id, index)))
        {
            yield return new TestCaseData(
                    new ExecuteFileAnalysisCommand(id, FileAnalysisTestData.JobId, FileAnalysisType.Metadata),
                    nameof(ExecuteFileAnalysisCommand.AnalysisPublicId))
                .SetName($"FA-02-01 ExecuteAsync_ShouldReturnContentInvalidReferenceForAnalysisPublicId_{index + 1}");
            yield return new TestCaseData(
                    new ExecuteFileAnalysisCommand(PublicId(600_501), id, FileAnalysisType.Metadata),
                    nameof(ExecuteFileAnalysisCommand.JobId))
                .SetName($"FA-02-01 ExecuteAsync_ShouldReturnContentInvalidReferenceForJobId_{index + 1}");
        }
    }

    private static IEnumerable<TestCaseData> AlreadyHandledCases()
    {
        foreach (var status in new[] { FileAnalysisStatus.Completed, FileAnalysisStatus.Partial, FileAnalysisStatus.Failed })
        {
            yield return new TestCaseData(status, false)
                .SetName($"FA-02-03 ExecuteAsync_ShouldReturnStored{status}Outcome");
        }

        yield return new TestCaseData(FileAnalysisStatus.Processing, true)
            .SetName("FA-02-03 ExecuteAsync_ShouldReturnProcessingOwnedByAnotherJob");
    }

    private static IEnumerable<TestCaseData> ClaimConflictCases()
    {
        yield return new TestCaseData(FileAnalysisStatus.Processing, null)
            .SetName("FA-02-06 ExecuteAsync_ShouldReturnOtherJobProcessingAfterClaimConflict");
        yield return new TestCaseData(FileAnalysisStatus.Failed, ErrorCodes.FileAnalysis.ScanDisabled)
            .SetName("FA-02-06 ExecuteAsync_ShouldReturnCancelledOutcomeAfterClaimConflict");
    }

    private static IEnumerable<TestCaseData> UnavailableTargetCases()
    {
        foreach (var status in new[] { FileAnalysisStatus.Pending, FileAnalysisStatus.Processing })
        {
            foreach (var lifecycle in new[] { ContentLifecycleStatus.Purging, ContentLifecycleStatus.Purged })
            {
                yield return new TestCaseData(status, lifecycle, SpaceStatus.Active)
                    .SetName($"FA-02-07 ExecuteAsync_ShouldFail{status}AnalysisFor{lifecycle}File");
            }

            foreach (var space in new[] { SpaceStatus.Deleting, SpaceStatus.Deleted })
            {
                yield return new TestCaseData(status, ContentLifecycleStatus.Active, space)
                    .SetName($"FA-02-07 ExecuteAsync_ShouldFail{status}AnalysisFor{space}Space");
            }
        }
    }

    private static IEnumerable<TestCaseData> AppliedMetadataFallbackCases()
    {
        foreach (var kind in new[] { "IMAGE", "VIDEO" })
        {
            foreach (var status in new[]
                { FileAnalysisStatus.Pending, FileAnalysisStatus.Processing, FileAnalysisStatus.Failed })
            {
                yield return new TestCaseData(kind, status)
                    .SetName($"FA-02-39 ExecuteAsync_ShouldGenerate{kind}ThumbnailWhileLatestMetadataIs{status}");
            }
        }
    }

    private static IEnumerable<TestCaseData> UnsupportedAppliedMetadataCases()
    {
        yield return new TestCaseData((FileMetadataReadSnapshot?)null)
            .SetName("FA-02-40 ExecuteAsync_ShouldFailThumbnailWithoutAppliedMetadata");
        yield return new TestCaseData(new FileMetadataReadSnapshot(null))
            .SetName("FA-02-40 ExecuteAsync_ShouldFailThumbnailWithoutAppliedKind");
        yield return new TestCaseData(new FileMetadataReadSnapshot("TEXT"))
            .SetName("FA-02-40 ExecuteAsync_ShouldFailThumbnailForUnsupportedAppliedKind");
    }

    private static IEnumerable<TestCaseData> MaliciousConflictCases()
    {
        yield return new TestCaseData(FileScanStatus.Pending, 1)
            .SetName("FA-02-41 ExecuteAsync_ShouldAuditMaliciousTransitionOnceAfterConflict");
        yield return new TestCaseData(FileScanStatus.Skipped, 0)
            .SetName("FA-02-41 ExecuteAsync_ShouldNotAuditWhenFileWasSkippedAfterConflict");
        yield return new TestCaseData(FileScanStatus.Malicious, 0)
            .SetName("FA-02-41 ExecuteAsync_ShouldNotAuditWhenFileIsAlreadyMalicious");
    }

    private static IEnumerable<TestCaseData> MaliciousResultCases()
    {
        yield return new TestCaseData(null, false)
            .SetName("FA-02-08 ExecuteAsync_ShouldApplyCompletedMaliciousResult");
        yield return new TestCaseData(FileAnalysisTestData.ScanIncomplete, false)
            .SetName("FA-02-08 ExecuteAsync_ShouldApplyPartialMaliciousResult");
        yield return new TestCaseData(FileAnalysisTestData.ScanIncomplete, true)
            .SetName("FA-02-08 ExecuteAsync_ShouldApplyPartialMaliciousResultToPurgingFile");
    }

    private static IEnumerable<TestCaseData> PassedWithoutFileMutationCases()
    {
        foreach (var scan in new[] { FileScanStatus.Passed, FileScanStatus.Failed })
        {
            yield return new TestCaseData(scan, ContentLifecycleStatus.Active, SpaceStatus.Active)
                .SetName($"FA-02-10 ExecuteAsync_ShouldPreserve{scan}File");
        }

        yield return new TestCaseData(FileScanStatus.Pending, ContentLifecycleStatus.Purged, SpaceStatus.Active)
            .SetName("FA-02-10 ExecuteAsync_ShouldPreservePurgedFile");
        yield return new TestCaseData(FileScanStatus.Pending, ContentLifecycleStatus.Active, SpaceStatus.Deleting)
            .SetName("FA-02-10 ExecuteAsync_ShouldPreserveFileInDeletingSpace");
        yield return new TestCaseData(FileScanStatus.Pending, ContentLifecycleStatus.Active, SpaceStatus.Deleted)
            .SetName("FA-02-10 ExecuteAsync_ShouldPreserveFileInDeletedSpace");
    }

    private static IEnumerable<TestCaseData> FirstMetadataCases()
    {
        foreach (var preview in new[] { "IMAGE", "VIDEO" })
        {
            foreach (var scan in new[] { FileScanStatus.Pending, FileScanStatus.Malicious })
            {
                yield return new TestCaseData(preview, scan)
                    .SetName($"FA-02-11 ExecuteAsync_ShouldApplyFirstMetadata{preview}For{scan}File");
            }
        }
    }

    private static IEnumerable<TestCaseData> MetadataWithoutDerivativesCases()
    {
        foreach (var group in new[] { "inode", "unknown" })
        {
            yield return new TestCaseData(group, null)
                .SetName($"FA-02-12 ExecuteAsync_ShouldApplyCompleted{group}Metadata");
            yield return new TestCaseData(group, FileAnalysisTestData.ScanIncomplete)
                .SetName($"FA-02-12 ExecuteAsync_ShouldApplyPartial{group}Metadata");
        }
    }

    private static IEnumerable<TestCaseData> PointerNotAdvancedCases()
    {
        yield return new TestCaseData(FileAnalysisType.Metadata)
            .SetName("FA-02-14 ExecuteAsync_ShouldNotApplyMetadataSideEffectsWhenPointerDoesNotAdvance");
        yield return new TestCaseData(FileAnalysisType.Thumbnail)
            .SetName("FA-02-14 ExecuteAsync_ShouldNotApplyThumbnailSideEffectsWhenPointerDoesNotAdvance");
    }

    private static IEnumerable<TestCaseData> UnavailableMetadataResultCases()
    {
        var targets = new[]
        {
            (Lifecycle: ContentLifecycleStatus.Purging, Space: SpaceStatus.Active, Name: "PurgingFile"),
            (Lifecycle: ContentLifecycleStatus.Purged, Space: SpaceStatus.Active, Name: "PurgedFile"),
            (Lifecycle: ContentLifecycleStatus.Active, Space: SpaceStatus.Deleting, Name: "DeletingSpace"),
            (Lifecycle: ContentLifecycleStatus.Active, Space: SpaceStatus.Deleted, Name: "DeletedSpace"),
        };
        foreach (var target in targets)
        {
            foreach (var warning in new string?[] { null, FileAnalysisTestData.ScanIncomplete })
            {
                var status = warning is null ? "Completed" : "Partial";
                yield return new TestCaseData(warning, target.Lifecycle, target.Space)
                    .SetName($"FA-02-15 ExecuteAsync_ShouldRecord{status}MetadataFor{target.Name}");
            }
        }
    }

    private static IEnumerable<TestCaseData> UnavailableThumbnailResultCases()
    {
        var targets = new[]
        {
            (Lifecycle: ContentLifecycleStatus.Purging, Space: SpaceStatus.Active, Name: "PurgingFile"),
            (Lifecycle: ContentLifecycleStatus.Purged, Space: SpaceStatus.Active, Name: "PurgedFile"),
            (Lifecycle: ContentLifecycleStatus.Active, Space: SpaceStatus.Deleting, Name: "DeletingSpace"),
            (Lifecycle: ContentLifecycleStatus.Active, Space: SpaceStatus.Deleted, Name: "DeletedSpace"),
        };
        foreach (var target in targets)
        {
            foreach (var deletionFails in new[] { false, true })
            {
                var cleanup = deletionFails ? "WhenDeletionFails" : string.Empty;
                yield return new TestCaseData(target.Lifecycle, target.Space, deletionFails)
                    .SetName($"FA-02-17 ExecuteAsync_ShouldDeleteCurrentAssetFor{target.Name}{cleanup}");
            }
        }
    }

    private static IEnumerable<TestCaseData> LateResultCases()
    {
        yield return new TestCaseData(
                FileAnalysisType.MalwareScan, FileAnalysisStatus.Failed, ErrorCodes.FileAnalysis.ScanDisabled)
            .SetName("FA-02-18 ExecuteAsync_ShouldDiscardScanResultAfterCancellation");
        yield return new TestCaseData(
                FileAnalysisType.Thumbnail, FileAnalysisStatus.Failed, FileAnalysisTestData.Timeout)
            .SetName("FA-02-18 ExecuteAsync_ShouldDeleteAssetAfterTimeoutFailure");
        yield return new TestCaseData(FileAnalysisType.Thumbnail, FileAnalysisStatus.Completed, null)
            .SetName("FA-02-18 ExecuteAsync_ShouldPreserveAssetAfterOtherCompletion");
        yield return new TestCaseData(
                FileAnalysisType.Thumbnail, FileAnalysisStatus.Partial, FileAnalysisTestData.ScanIncomplete)
            .SetName("FA-02-18 ExecuteAsync_ShouldPreserveAssetAfterOtherPartialCompletion");
    }

    private static IEnumerable<TestCaseData> TransientFailureCases()
    {
        yield return new TestCaseData(FileAnalysisTestData.ProviderFailed)
            .SetName("FA-02-20 ExecuteAsync_ShouldScheduleRetryForProviderFailure");
        yield return new TestCaseData(FileAnalysisTestData.Timeout)
            .SetName("FA-02-20 ExecuteAsync_ShouldScheduleRetryForTimeout");
    }

    private static IEnumerable<TestCaseData> TerminalFailureCases()
    {
        foreach (var type in new[] { FileAnalysisType.Metadata, FileAnalysisType.Thumbnail })
        {
            foreach (var error in new[] { FileAnalysisTestData.Unsupported, FileAnalysisTestData.StorageMissing })
            {
                yield return new TestCaseData(type, error)
                    .SetName($"FA-02-21 ExecuteAsync_ShouldRecordTerminal{type}Failure_{error}");
            }
        }
    }

    private static IEnumerable<TestCaseData> ExhaustedMalwareFailureCases()
    {
        // 점유하면 시도 수가 3이 되어 최대 시도 수 3에 이른다.
        yield return new TestCaseData(2, 1)
            .SetName("FA-02-22 ExecuteAsync_ShouldFailFileScanWhenMaxAttemptsAreReached");
        // 시도 여유는 있지만 순서를 더 올릴 수 없어 ScheduleRetry가 ANALYSIS_RETRY_EXHAUSTED를 돌려준다.
        yield return new TestCaseData(1, int.MaxValue)
            .SetName("FA-02-22 ExecuteAsync_ShouldFailFileScanWhenExecutionSequenceCannotAdvance");
    }

    private static IEnumerable<TestCaseData> LateAfterConflictCases()
    {
        yield return new TestCaseData(false, FileAnalysisStatus.Completed, null)
            .SetName("FA-02-25 ExecuteAsync_ShouldDiscardCompletionAfterOtherDeliveryCompleted");
        yield return new TestCaseData(false, FileAnalysisStatus.Failed, FileAnalysisTestData.Timeout)
            .SetName("FA-02-25 ExecuteAsync_ShouldDiscardCompletionAfterRecoveryTimeout");
        yield return new TestCaseData(true, FileAnalysisStatus.Completed, null)
            .SetName("FA-02-25 ExecuteAsync_ShouldDiscardFailureAfterOtherDeliveryCompleted");
        yield return new TestCaseData(true, FileAnalysisStatus.Failed, FileAnalysisTestData.Timeout)
            .SetName("FA-02-25 ExecuteAsync_ShouldDiscardFailureAfterRecoveryTimeout");
    }

    private static IEnumerable<TestCaseData> NonThumbnailPreviewCases()
    {
        foreach (var previewKind in new[] { "TEXT", "PDF", "AUDIO" })
        {
            yield return new TestCaseData(previewKind)
                .SetName($"FA-02-26 ExecuteAsync_ShouldApplyFirstMetadataTagWithoutThumbnailFor{previewKind}");
        }
    }

    private static IEnumerable<TestCaseData> TerminalMalwareFailureCases()
    {
        yield return new TestCaseData(FileAnalysisTestData.StorageMissing, false)
            .SetName("FA-02-28 ExecuteAsync_ShouldFailPendingFileScanForMissingStorageObject");
        yield return new TestCaseData(ErrorCodes.FileAnalysis.SchemaInvalid, true)
            .SetName("FA-02-28 ExecuteAsync_ShouldFailPendingFileScanForInvalidScannerResult");
    }

    private static Guid PublicId(long value) =>
        global::CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots.PublicId(value);
}
