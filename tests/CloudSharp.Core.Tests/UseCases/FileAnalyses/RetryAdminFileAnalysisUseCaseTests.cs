using CloudSharp.Core.Abstractions.Observability;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.UseCases.FileAnalyses.AdminRetries;
using NUnit.Framework;
using ContentFile = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Core.Tests.UseCases.FileAnalyses;

public sealed class RetryAdminFileAnalysisUseCaseTests
{
    private const string Reason = "Operator approved another analysis attempt.";

    [TestCase(TestName = "FA-08-NULL ExecuteAsync_ShouldThrowArgumentNullException")]
    public void ExecuteAsync_ShouldThrowArgumentNullException()
    {
        var harness = new FileAnalysisTestHarness();

        Assert.ThrowsAsync<ArgumentNullException>(async () => await harness.RetryAdmin.ExecuteAsync(null!));

        harness.AssertNoDependencyCalls();
    }

    [TestCaseSource(nameof(InvalidCommands))]
    public async Task ExecuteAsync_ShouldReturnValidationError(
        RetryAdminFileAnalysisCommand command,
        string errorCode,
        string propertyName)
    {
        var harness = new FileAnalysisTestHarness();

        var result = await harness.RetryAdmin.ExecuteAsync(command);

        FileAnalysisTestData.Failure(result, errorCode, propertyName);
        harness.AssertNoDependencyCalls();
    }

    [TestCaseSource(nameof(ArchivedThumbnailCases))]
    public async Task ExecuteAsync_ShouldPlanArchivedThumbnailRetryWithCurrentExecutor(FileAnalysisStatus status)
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File(status: ContentLifecycleStatus.Trashed, name: "Archive.webp");
        var previous = FileAnalysisTestData.Analysis(
            file: file, type: FileAnalysisType.Thumbnail, status: status, sequence: 4, attempt: 3,
            provider: "legacy-provider", modelVersion: "legacy-model");
        harness.Seed(previous, file, SpaceStatus.Archived, MountStatus.Archived);
        var admin = FileAnalysisTestData.Admin();

        var result = await harness.RetryAdmin.ExecuteAsync(
            new RetryAdminFileAnalysisCommand(admin, previous.PublicId, Reason));

        var dto = FileAnalysisTestData.Success(result);
        var add = harness.AnalysisAdds.Single();
        var settings = harness.Settings.Executors[FileAnalysisType.Thumbnail];
        Assert.That(harness.AnalysisReads, Is.EqualTo(new[] { ((long?)null, previous.PublicId) }));
        Assert.That(harness.LatestReads, Is.EqualTo(new[] { (file.Id, FileAnalysisType.Thumbnail) }));
        Assert.That(harness.Calls, Is.EqualTo(new[]
        {
            "transaction.begin", "analysis.read", "file.lock-access", "file.read-access", "analysis.read-latest",
            "analysis.add", "analysis.event-planned", "analysis.audit", "save", "transaction.commit",
        }));
        Assert.That(add.Analysis.PublicId, Is.Not.EqualTo(previous.PublicId));
        Assert.That(add.Analysis.PublicId.Version, Is.EqualTo(7));
        Assert.That(add.Analysis.ExecutionSequence, Is.EqualTo(5));
        Assert.That(add.Analysis.Attempt, Is.Zero);
        Assert.That(add.Analysis.Status, Is.EqualTo(FileAnalysisStatus.Pending));
        Assert.That(add.Analysis.SchemaVersion, Is.EqualTo(settings.SchemaVersion));
        Assert.That(add.Analysis.Provider, Is.EqualTo(settings.Provider));
        Assert.That(add.Analysis.ModelVersion, Is.EqualTo(settings.ModelVersion));
        Assert.That(add.Analysis.CreatedAt, Is.EqualTo(FileAnalysisTestData.Now));
        Assert.That(harness.AnalysisUpdates, Is.Empty);
        Assert.That(harness.FileUpdates, Is.Empty);
        Assert.That(harness.PointerAdvances, Is.Empty);
        Assert.That(harness.ScanPolicyReadCount, Is.Zero);
        var planned = harness.PlannedEvents.Single();
        Assert.That(planned.AnalysisPublicId, Is.EqualTo(add.Analysis.PublicId));
        Assert.That(planned.AvailableAt, Is.EqualTo(FileAnalysisTestData.Now));
        AssertAudit(harness, previous.PublicId, add.Analysis.PublicId, admin);
        Assert.That(dto.AnalysisPublicId, Is.EqualTo(add.Analysis.PublicId));
        Assert.That(dto.AnalysisType, Is.EqualTo(FileAnalysisType.Thumbnail));
        Assert.That(dto.Status, Is.EqualTo(FileAnalysisStatus.Pending));
        Assert.That(dto.ErrorCode, Is.Null);
        Assert.That(dto.Attempt, Is.Zero);
        Assert.That(dto.ExecutionSequence, Is.EqualTo(5));
        Assert.That(dto.FilePublicId, Is.EqualTo(file.PublicId));
        Assert.That(dto.FileName, Is.EqualTo(file.Name));
        Assert.That(dto.CreatedAt, Is.EqualTo(FileAnalysisTestData.Now));
        Assert.That(dto.CompletedAt, Is.Null);
        Assert.That(dto.SpacePublicId, Is.EqualTo(PublicId(file.SpaceId)));
        Assert.That(dto.MountPublicId, Is.EqualTo(PublicId(300_000 + file.MountId)));
        Assert.That(dto.Provider, Is.EqualTo(settings.Provider));
        Assert.That(dto.ModelVersion, Is.EqualTo(settings.ModelVersion));
        Assert.That(harness.Transaction.CommitCount, Is.EqualTo(1));
        Assert.That(harness.Transaction.RollbackCount, Is.Zero);
    }

    [TestCase(TestName = "FA-08-03 ExecuteAsync_ShouldRequestArchivedMalwareRescan")]
    public async Task ExecuteAsync_ShouldRequestArchivedMalwareRescan()
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File(scanStatus: FileScanStatus.Failed, version: 12);
        var previous = FileAnalysisTestData.Analysis(
            file: file, type: FileAnalysisType.MalwareScan, status: FileAnalysisStatus.Failed,
            sequence: 6, attempt: 3);
        harness.Seed(previous, file, SpaceStatus.Archived, MountStatus.Archived);
        var admin = FileAnalysisTestData.Admin();

        var result = await harness.RetryAdmin.ExecuteAsync(
            new RetryAdminFileAnalysisCommand(admin, previous.PublicId, Reason));

        var dto = FileAnalysisTestData.Success(result);
        var fileUpdate = harness.FileUpdates.Single();
        Assert.That(fileUpdate.ExpectedVersion, Is.EqualTo(12));
        Assert.That(fileUpdate.File.ScanStatus, Is.EqualTo(FileScanStatus.Pending));
        Assert.That(fileUpdate.File.Version, Is.EqualTo(13));
        Assert.That(fileUpdate.File.UpdatedAt, Is.EqualTo(FileAnalysisTestData.Now));
        var add = harness.AnalysisAdds.Single();
        Assert.That(add.Analysis.ExecutionSequence, Is.EqualTo(7));
        Assert.That(add.Analysis.Attempt, Is.Zero);
        Assert.That(add.Analysis.Status, Is.EqualTo(FileAnalysisStatus.Pending));
        Assert.That(fileUpdate.TransactionId, Is.EqualTo(add.TransactionId));
        Assert.That(harness.PlannedEvents.Single().TransactionId, Is.EqualTo(add.TransactionId));
        AssertAudit(harness, previous.PublicId, add.Analysis.PublicId, admin);
        Assert.That(harness.ScanPolicyReadCount, Is.EqualTo(1));
        Assert.That(dto.AnalysisPublicId, Is.EqualTo(add.Analysis.PublicId));
        Assert.That(dto.Status, Is.EqualTo(FileAnalysisStatus.Pending));
        Assert.That(dto.Attempt, Is.Zero);
        Assert.That(harness.Transaction.CommitCount, Is.EqualTo(1));
    }

    [TestCaseSource(nameof(NotFoundCases))]
    public async Task ExecuteAsync_ShouldReturnResourceNotFound(
        bool missingAnalysis,
        ContentLifecycleStatus lifecycleStatus)
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File(status: lifecycleStatus);
        var previous = FileAnalysisTestData.Analysis(file: file, status: FileAnalysisStatus.Failed);
        if (!missingAnalysis)
        {
            harness.Seed(previous, file);
        }

        var publicId = missingAnalysis ? PublicId(600_999) : previous.PublicId;
        var result = await harness.RetryAdmin.ExecuteAsync(
            new RetryAdminFileAnalysisCommand(FileAnalysisTestData.Admin(), publicId, Reason));

        FileAnalysisTestData.Failure(result, ErrorCodes.Common.ResourceNotFound);
        Assert.That(harness.AnalysisReads, Is.EqualTo(new[] { ((long?)null, publicId) }));
        Assert.That(harness.ScanPolicyReadCount, Is.Zero);
        harness.AssertRejectedInTransaction();
    }

    [TestCaseSource(nameof(DeletingSpaces))]
    public async Task ExecuteAsync_ShouldReturnAnalysisInvalidStateForDeletingSpace(SpaceStatus spaceStatus)
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File();
        var previous = FileAnalysisTestData.Analysis(file: file, status: FileAnalysisStatus.Failed);
        harness.Seed(previous, file, spaceStatus);

        var result = await harness.RetryAdmin.ExecuteAsync(
            new RetryAdminFileAnalysisCommand(FileAnalysisTestData.Admin(), previous.PublicId, Reason));

        FileAnalysisTestData.Failure(result, ErrorCodes.FileAnalysis.InvalidState);
        Assert.That(harness.FileReads, Is.EqualTo(new[] { file.Id }));
        harness.AssertRejectedInTransaction();
    }

    [TestCaseSource(nameof(IneligibleCases))]
    public async Task ExecuteAsync_ShouldReturnAnalysisInvalidStateForIneligibleTarget(
        FileAnalysisStatus status,
        string? errorCode,
        bool newerExecutionExists)
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File(scanStatus: FileScanStatus.Failed);
        var previous = FileAnalysisTestData.Analysis(
            file: file, status: status, sequence: 4, errorCode: errorCode);
        harness.Seed(previous, file);
        if (newerExecutionExists)
        {
            harness.Seed(FileAnalysisTestData.Analysis(
                id: 502, file: file, status: FileAnalysisStatus.Failed, sequence: 5));
        }

        var result = await harness.RetryAdmin.ExecuteAsync(
            new RetryAdminFileAnalysisCommand(FileAnalysisTestData.Admin(), previous.PublicId, Reason));

        FileAnalysisTestData.Failure(result, ErrorCodes.FileAnalysis.InvalidState);
        Assert.That(harness.ScanPolicyReadCount, Is.Zero);
        harness.AssertRejectedInTransaction();
    }

    [TestCaseSource(nameof(MalwarePreconditionCases))]
    public async Task ExecuteAsync_ShouldRejectAdminRescanWhenUnavailable(
        bool scanEnabled,
        FileScanStatus scanStatus,
        string expectedError)
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File(scanStatus: scanStatus);
        var previous = FileAnalysisTestData.Analysis(
            file: file, type: FileAnalysisType.MalwareScan, status: FileAnalysisStatus.Failed);
        harness.Seed(previous, file);
        harness.ScanPolicy = FileAnalysisTestData.ScanPolicy(scanEnabled);

        var result = await harness.RetryAdmin.ExecuteAsync(
            new RetryAdminFileAnalysisCommand(FileAnalysisTestData.Admin(), previous.PublicId, Reason));

        FileAnalysisTestData.Failure(result, expectedError);
        Assert.That(harness.ScanPolicyReadCount, Is.EqualTo(1));
        harness.AssertRejectedInTransaction();
    }

    [TestCase(TestName = "FA-08-08 ExecuteAsync_ShouldRetryAdminRescanOnceWithLatestSnapshot")]
    public async Task ExecuteAsync_ShouldRetryAdminRescanOnceWithLatestSnapshot()
    {
        var harness = new FileAnalysisTestHarness();
        var original = FileAnalysisTestData.File(scanStatus: FileScanStatus.Failed, version: 12);
        var latest = FileAnalysisTestData.File(scanStatus: FileScanStatus.Failed, version: 13);
        var previous = FileAnalysisTestData.Analysis(
            file: original, type: FileAnalysisType.MalwareScan, status: FileAnalysisStatus.Failed,
            sequence: 4, attempt: 3);
        harness.Seed(previous, original, SpaceStatus.Archived, MountStatus.Archived);
        harness.ScriptFileReads(
            original.Id,
            FileAnalysisTestData.Access(original, SpaceStatus.Archived, MountStatus.Archived),
            FileAnalysisTestData.Access(latest, SpaceStatus.Archived, MountStatus.Archived));
        harness.SaveOutcomes.Enqueue(FileAnalysisTestData.Error(ErrorCodes.Common.PreconditionFailed));
        harness.SaveOutcomes.Enqueue(null);
        var admin = FileAnalysisTestData.Admin();

        var result = await harness.RetryAdmin.ExecuteAsync(
            new RetryAdminFileAnalysisCommand(admin, previous.PublicId, Reason));

        var dto = FileAnalysisTestData.Success(result);
        Assert.That(harness.FileUpdates.Select(item => item.ExpectedVersion), Is.EqualTo(new long[] { 12, 13 }));
        Assert.That(harness.AnalysisAdds, Has.Count.EqualTo(2));
        Assert.That(harness.PlannedEvents, Has.Count.EqualTo(2));
        Assert.That(harness.Audits, Has.Count.EqualTo(2));
        Assert.That(harness.Audits.Select(item => item.Audit.Reason), Is.All.EqualTo(Reason));
        Assert.That(harness.Audits.Select(item => item.Audit.Actor), Is.All.EqualTo(admin.Actor));
        Assert.That(harness.Saves, Has.Count.EqualTo(2));
        Assert.That(harness.ScanPolicyReadCount, Is.EqualTo(2));
        Assert.That(harness.AnalysisReads, Has.Count.EqualTo(2));
        Assert.That(harness.Calls.Count(call => call == "file.lock-access"), Is.EqualTo(2));
        Assert.That(harness.TreeLocks, Is.Empty);
        Assert.That(harness.AuditAlerts, Is.Empty);
        Assert.That(harness.Transaction.RollbackCount, Is.EqualTo(1));
        Assert.That(harness.Transaction.CommitCount, Is.EqualTo(1));
        Assert.That(dto.AnalysisPublicId, Is.EqualTo(harness.AnalysisAdds.Last().Analysis.PublicId));
        Assert.That(harness.Transaction.CommittedTransactionIds,
            Does.Contain(harness.AnalysisAdds.Last().TransactionId));
    }

    [TestCase(TestName = "FA-08-09 ExecuteAsync_ShouldRollbackDuplicateAdminRetryWithoutSequenceRetry")]
    public async Task ExecuteAsync_ShouldRollbackDuplicateAdminRetryWithoutSequenceRetry()
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File(scanStatus: FileScanStatus.Failed, version: 12);
        var previous = FileAnalysisTestData.Analysis(
            file: file, type: FileAnalysisType.MalwareScan, status: FileAnalysisStatus.Failed);
        harness.Seed(previous, file, SpaceStatus.Archived, MountStatus.Archived);
        harness.AnalysisAddFailure = FileAnalysisTestData.Error(ErrorCodes.FileAnalysis.InvalidState);

        var result = await harness.RetryAdmin.ExecuteAsync(
            new RetryAdminFileAnalysisCommand(FileAnalysisTestData.Admin(), previous.PublicId, Reason));

        FileAnalysisTestData.Failure(result, ErrorCodes.FileAnalysis.InvalidState);
        Assert.That(harness.AnalysisAdds, Has.Count.EqualTo(1));
        Assert.That(harness.FileUpdates, Has.Count.EqualTo(1));
        Assert.That(harness.Saves, Is.Empty);
        Assert.That(harness.Transaction.RollbackCount, Is.EqualTo(1));
        Assert.That(harness.Transaction.CommitCount, Is.Zero);
        Assert.That(harness.RolledBackCalls, Does.Contain("analysis.add"));
        Assert.That(harness.RolledBackCalls, Does.Contain("file.update"));
    }

    [TestCase(TestName = "FA-08-10 ExecuteAsync_ShouldRollbackAdminRetryWhenAuditFails")]
    public async Task ExecuteAsync_ShouldRollbackAdminRetryWhenAuditFails()
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File();
        var previous = FileAnalysisTestData.Analysis(
            file: file, type: FileAnalysisType.Thumbnail, status: FileAnalysisStatus.Failed);
        harness.Seed(previous, file, SpaceStatus.Archived, MountStatus.Archived);
        harness.AuditFailure = FileAnalysisTestData.Error(ErrorCodes.Common.DependencyUnavailable);

        var result = await harness.RetryAdmin.ExecuteAsync(
            new RetryAdminFileAnalysisCommand(FileAnalysisTestData.Admin(), previous.PublicId, Reason));

        FileAnalysisTestData.Failure(result, ErrorCodes.Common.DependencyUnavailable);
        Assert.That(harness.AnalysisAdds, Has.Count.EqualTo(1));
        Assert.That(harness.Audits, Has.Count.EqualTo(1));
        Assert.That(harness.Audits.Single().Audit.Reason, Is.EqualTo(Reason));
        Assert.That(harness.Saves, Is.Empty);
        Assert.That(harness.Transaction.CommitCount, Is.Zero);
        Assert.That(harness.Transaction.RollbackCount, Is.EqualTo(1));
        Assert.That(harness.RolledBackCalls, Does.Contain("analysis.add"));
        Assert.That(harness.RolledBackCalls, Does.Contain("analysis.audit"));
        Assert.That(harness.AuditAlerts, Is.EqualTo(new[]
        {
            new RecordedAuditAlert(FileAnalysisAuditKind.Retry, file.PublicId,
                harness.AnalysisAdds.Single().Analysis.PublicId, ErrorCodes.Common.DependencyUnavailable),
        }));
    }

    [TestCase(TestName = "FA-08-10 ExecuteAsync_ShouldAlertAndRethrowWhenAuditThrows")]
    public void ExecuteAsync_ShouldAlertAndRethrowWhenAuditThrows()
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File();
        var previous = FileAnalysisTestData.Analysis(
            file: file, type: FileAnalysisType.Thumbnail, status: FileAnalysisStatus.Failed);
        harness.Seed(previous, file);
        harness.AuditException = new NotSupportedException("secret detail");

        Assert.ThrowsAsync<NotSupportedException>(() => harness.RetryAdmin.ExecuteAsync(
            new RetryAdminFileAnalysisCommand(FileAnalysisTestData.Admin(), previous.PublicId, Reason)));

        Assert.That(harness.Transaction.CommitCount, Is.Zero);
        Assert.That(harness.Transaction.RollbackCount, Is.EqualTo(1));
        Assert.That(harness.AuditAlerts.Single().Cause, Is.EqualTo(nameof(NotSupportedException)));
    }

    [TestCase(TestName = "FA-08-10 ExecuteAsync_ShouldNotAlertWhenCancelledDuringAudit")]
    public void ExecuteAsync_ShouldNotAlertWhenCancelledDuringAudit()
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File();
        var previous = FileAnalysisTestData.Analysis(
            file: file, type: FileAnalysisType.Thumbnail, status: FileAnalysisStatus.Failed);
        harness.Seed(previous, file);
        harness.AuditException = new OperationCanceledException();

        Assert.ThrowsAsync<OperationCanceledException>(() => harness.RetryAdmin.ExecuteAsync(
            new RetryAdminFileAnalysisCommand(FileAnalysisTestData.Admin(), previous.PublicId, Reason)));

        Assert.That(harness.Transaction.RollbackCount, Is.EqualTo(1));
        Assert.That(harness.AuditAlerts, Is.Empty);
    }

    [TestCase(TestName = "FA-08-11 ExecuteAsync_ShouldReturnRequestConflictAfterTwoAdminVersionConflicts")]
    public async Task ExecuteAsync_ShouldReturnRequestConflictAfterTwoAdminVersionConflicts()
    {
        var harness = new FileAnalysisTestHarness();
        var original = FileAnalysisTestData.File(scanStatus: FileScanStatus.Failed, version: 12);
        var latest = FileAnalysisTestData.File(scanStatus: FileScanStatus.Failed, version: 13);
        var previous = FileAnalysisTestData.Analysis(
            file: original, type: FileAnalysisType.MalwareScan, status: FileAnalysisStatus.Failed);
        harness.Seed(previous, original, SpaceStatus.Archived, MountStatus.Archived);
        harness.ScriptFileReads(
            original.Id,
            FileAnalysisTestData.Access(original, SpaceStatus.Archived, MountStatus.Archived),
            FileAnalysisTestData.Access(latest, SpaceStatus.Archived, MountStatus.Archived));
        harness.SaveOutcomes.Enqueue(FileAnalysisTestData.Error(ErrorCodes.Common.PreconditionFailed));
        harness.SaveOutcomes.Enqueue(FileAnalysisTestData.Error(ErrorCodes.Common.PreconditionFailed));

        var result = await harness.RetryAdmin.ExecuteAsync(
            new RetryAdminFileAnalysisCommand(FileAnalysisTestData.Admin(), previous.PublicId, Reason));

        FileAnalysisTestData.Failure(result, ErrorCodes.Common.RequestConflict);
        Assert.That(harness.Saves, Has.Count.EqualTo(2));
        Assert.That(harness.FileUpdates, Has.Count.EqualTo(2));
        Assert.That(harness.AnalysisAdds, Has.Count.EqualTo(2));
        Assert.That(harness.Transaction.RollbackCount, Is.EqualTo(2));
        Assert.That(harness.Transaction.CommitCount, Is.Zero);
        Assert.That(harness.ScanPolicyReadCount, Is.EqualTo(2));
        Assert.That(harness.CommittedCalls, Is.Empty);
    }

    private static void AssertAudit(
        FileAnalysisTestHarness harness,
        Guid previousPublicId,
        Guid newPublicId,
        AuthorizedAdminContext admin)
    {
        var audit = harness.Audits.Single().Audit;
        Assert.That(audit.PreviousAnalysisPublicId, Is.EqualTo(previousPublicId));
        Assert.That(audit.NewAnalysisPublicId, Is.EqualTo(newPublicId));
        Assert.That(audit.SpacePublicId, Is.Not.EqualTo(Guid.Empty));
        Assert.That(audit.Actor, Is.EqualTo(admin.Actor));
        Assert.That(audit.Reason, Is.EqualTo(Reason));
        Assert.That(harness.Audits.Single().TransactionId,
            Is.EqualTo(harness.AnalysisAdds.Single().TransactionId));
    }

    private static IEnumerable<TestCaseData> InvalidCommands()
    {
        var admin = FileAnalysisTestData.Admin();
        yield return new TestCaseData(new RetryAdminFileAnalysisCommand(null!, PublicId(600_501), Reason),
                ErrorCodes.Admin.AuthorizationContextRequired, nameof(RetryAdminFileAnalysisCommand.Admin))
            .SetName("FA-08-01 ExecuteAsync_ShouldReturnValidationErrorForMissingAdmin");
        foreach (var (id, index) in FileAnalysisTestData.InvalidPublicIds().Select((id, index) => (id, index)))
        {
            yield return new TestCaseData(new RetryAdminFileAnalysisCommand(admin, id, Reason),
                    ErrorCodes.Content.InvalidReference, nameof(RetryAdminFileAnalysisCommand.AnalysisPublicId))
                .SetName($"FA-08-01 ExecuteAsync_ShouldReturnValidationErrorForAnalysisPublicId_{index + 1}");
        }

        foreach (var (reason, index) in new string?[] { null, "", " " }.Select((reason, index) => (reason, index)))
        {
            yield return new TestCaseData(new RetryAdminFileAnalysisCommand(admin, PublicId(600_501), reason!),
                    ErrorCodes.Admin.ReasonRequired, nameof(RetryAdminFileAnalysisCommand.Reason))
                .SetName($"FA-08-01 ExecuteAsync_ShouldReturnValidationErrorForReason_{index + 1}");
        }
    }

    private static IEnumerable<TestCaseData> ArchivedThumbnailCases()
    {
        yield return new TestCaseData(FileAnalysisStatus.Failed)
            .SetName("FA-08-02 ExecuteAsync_ShouldPlanArchivedFailedThumbnailRetry");
        yield return new TestCaseData(FileAnalysisStatus.Partial)
            .SetName("FA-08-02 ExecuteAsync_ShouldPlanArchivedPartialThumbnailRetry");
    }

    private static IEnumerable<TestCaseData> NotFoundCases()
    {
        yield return new TestCaseData(true, ContentLifecycleStatus.Active)
            .SetName("FA-08-04 ExecuteAsync_ShouldReturnResourceNotFoundForMissingAnalysis");
        yield return new TestCaseData(false, ContentLifecycleStatus.Purging)
            .SetName("FA-08-04 ExecuteAsync_ShouldReturnResourceNotFoundForPurgingFile");
        yield return new TestCaseData(false, ContentLifecycleStatus.Purged)
            .SetName("FA-08-04 ExecuteAsync_ShouldReturnResourceNotFoundForPurgedFile");
    }

    private static IEnumerable<TestCaseData> DeletingSpaces()
    {
        yield return new TestCaseData(SpaceStatus.Deleting)
            .SetName("FA-08-05 ExecuteAsync_ShouldReturnAnalysisInvalidStateForDeletingSpace");
        yield return new TestCaseData(SpaceStatus.Deleted)
            .SetName("FA-08-05 ExecuteAsync_ShouldReturnAnalysisInvalidStateForDeletedSpace");
    }

    private static IEnumerable<TestCaseData> IneligibleCases()
    {
        yield return new TestCaseData(FileAnalysisStatus.Failed, FileAnalysisTestData.ProviderFailed, true)
            .SetName("FA-08-06 ExecuteAsync_ShouldRejectSupersededExecution");
        foreach (var status in new[] { FileAnalysisStatus.Pending, FileAnalysisStatus.Processing, FileAnalysisStatus.Completed })
        {
            yield return new TestCaseData(status, null, false)
                .SetName($"FA-08-06 ExecuteAsync_ShouldReject{status}Execution");
        }

        foreach (var code in new[] { ErrorCodes.FileAnalysis.ScanDisabled, FileAnalysisTestData.TargetUnavailable })
        {
            yield return new TestCaseData(FileAnalysisStatus.Failed, code, false)
                .SetName($"FA-08-06 ExecuteAsync_ShouldReject{code}");
        }
    }

    private static IEnumerable<TestCaseData> MalwarePreconditionCases()
    {
        yield return new TestCaseData(false, FileScanStatus.Failed, ErrorCodes.FileAnalysis.ScanDisabled)
            .SetName("FA-08-07 ExecuteAsync_ShouldRejectWhenScanDisabled");
        foreach (var status in new[] { FileScanStatus.Pending, FileScanStatus.Passed, FileScanStatus.Malicious, FileScanStatus.Skipped })
        {
            yield return new TestCaseData(true, status, ErrorCodes.File.InvalidStatus)
                .SetName($"FA-08-07 ExecuteAsync_ShouldReject{status}File");
        }
    }

    private static Guid PublicId(long value) =>
        global::CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots.PublicId(value);
}
