using CloudSharp.Core.Abstractions.Observability;
using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.UseCases.FileAnalyses.Retries;
using NUnit.Framework;
using ContentFile = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Core.Tests.UseCases.FileAnalyses;

public sealed class RetryFileAnalysisUseCaseTests
{
    [TestCase(TestName = "FA-06-NULL ExecuteAsync_ShouldThrowArgumentNullException")]
    public void ExecuteAsync_ShouldThrowArgumentNullException()
    {
        var harness = new FileAnalysisTestHarness();

        Assert.ThrowsAsync<ArgumentNullException>(async () => await harness.Retry.ExecuteAsync(null!));

        harness.AssertNoDependencyCalls();
    }

    [TestCaseSource(nameof(InvalidCommands))]
    public async Task ExecuteAsync_ShouldReturnValidationError(
        RetryFileAnalysisCommand command,
        string errorCode,
        string propertyName)
    {
        var harness = new FileAnalysisTestHarness();

        var result = await harness.Retry.ExecuteAsync(command);

        FileAnalysisTestData.Failure(result, errorCode, propertyName);
        harness.AssertNoDependencyCalls();
    }

    [TestCaseSource(nameof(LatestNonMalwareCases))]
    public async Task ExecuteAsync_ShouldPlanLatestNonMalwareRetryWithCurrentExecutor(
        FileAnalysisType type,
        FileAnalysisStatus status)
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File(name: "Latest name.pdf");
        var previous = FileAnalysisTestData.Analysis(
            file: file, type: type, status: status, sequence: 4, attempt: 3,
            provider: "legacy-provider", modelVersion: "legacy-model");
        harness.Seed(previous, file);
        var mount = FileAnalysisTestData.MountContext();

        var result = await harness.Retry.ExecuteAsync(
            new RetryFileAnalysisCommand(mount, previous.PublicId));

        var dto = FileAnalysisTestData.Success(result);
        var add = harness.AnalysisAdds.Single();
        var settings = harness.Settings.Executors[type];
        Assert.That(add.Analysis.PublicId, Is.Not.EqualTo(previous.PublicId));
        Assert.That(add.Analysis.PublicId.Version, Is.EqualTo(7));
        Assert.That(add.Analysis.ExecutionSequence, Is.EqualTo(5));
        Assert.That(add.Analysis.Attempt, Is.Zero);
        Assert.That(add.Analysis.Status, Is.EqualTo(FileAnalysisStatus.Pending));
        Assert.That(add.Analysis.SchemaVersion, Is.EqualTo(settings.SchemaVersion));
        Assert.That(add.Analysis.Provider, Is.EqualTo(settings.Provider));
        Assert.That(add.Analysis.ModelVersion, Is.EqualTo(settings.ModelVersion));
        Assert.That(add.Analysis.CreatedAt, Is.EqualTo(FileAnalysisTestData.Now));
        Assert.That(harness.AnalysisReads, Is.EqualTo(new[] { ((long?)mount.MountId, previous.PublicId) }));
        Assert.That(harness.LatestReads, Is.EqualTo(new[] { (file.Id, type) }));
        Assert.That(harness.TreeLocks, Is.EqualTo(new[] { (mount.MountId, ContentTreeLockMode.Shared) }));
        Assert.That(harness.Calls, Is.EqualTo(new[]
        {
            "transaction.begin", "mount.lock", "analysis.read-scoped", "file.lock-access", "file.read-access",
            "analysis.read-latest", "analysis.add", "analysis.event-planned", "analysis.audit", "save",
            "transaction.commit",
        }));
        Assert.That(harness.AnalysisUpdates, Is.Empty);
        Assert.That(harness.FileUpdates, Is.Empty);
        Assert.That(harness.PointerAdvances, Is.Empty);
        Assert.That(harness.ScanPolicyReadCount, Is.Zero);
        var planned = harness.PlannedEvents.Single();
        Assert.That(planned.AnalysisPublicId, Is.EqualTo(add.Analysis.PublicId));
        Assert.That(planned.AnalysisType, Is.EqualTo(type));
        Assert.That(planned.AvailableAt, Is.EqualTo(FileAnalysisTestData.Now));
        Assert.That(planned.TransactionId, Is.EqualTo(add.TransactionId));
        AssertAudit(harness, file, previous, mount);
        Assert.That(dto.AnalysisPublicId, Is.EqualTo(add.Analysis.PublicId));
        Assert.That(dto.AnalysisType, Is.EqualTo(type));
        Assert.That(dto.Status, Is.EqualTo(FileAnalysisStatus.Pending));
        Assert.That(dto.ErrorCode, Is.Null);
        Assert.That(dto.Attempt, Is.Zero);
        Assert.That(dto.ExecutionSequence, Is.EqualTo(5));
        Assert.That(dto.FilePublicId, Is.EqualTo(file.PublicId));
        Assert.That(dto.FileName, Is.EqualTo(file.Name));
        Assert.That(dto.CreatedAt, Is.EqualTo(FileAnalysisTestData.Now));
        Assert.That(dto.CompletedAt, Is.Null);
        Assert.That(harness.Transaction.CommitCount, Is.EqualTo(1));
        Assert.That(harness.Transaction.RollbackCount, Is.Zero);
    }

    [TestCase(TestName = "FA-06-03 ExecuteAsync_ShouldRequestRescanAndPlanMalwareRetry")]
    public async Task ExecuteAsync_ShouldRequestRescanAndPlanMalwareRetry()
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File(
            status: ContentLifecycleStatus.Trashed, scanStatus: FileScanStatus.Failed, version: 8);
        var previous = FileAnalysisTestData.Analysis(
            file: file, type: FileAnalysisType.MalwareScan, status: FileAnalysisStatus.Failed,
            sequence: 6, attempt: 3);
        harness.Seed(previous, file);
        var mount = FileAnalysisTestData.MountContext();

        var result = await harness.Retry.ExecuteAsync(
            new RetryFileAnalysisCommand(mount, previous.PublicId));

        var dto = FileAnalysisTestData.Success(result);
        var fileUpdate = harness.FileUpdates.Single();
        Assert.That(fileUpdate.ExpectedVersion, Is.EqualTo(8));
        Assert.That(fileUpdate.File.ScanStatus, Is.EqualTo(FileScanStatus.Pending));
        Assert.That(fileUpdate.File.Version, Is.EqualTo(9));
        Assert.That(fileUpdate.File.UpdatedAt, Is.EqualTo(FileAnalysisTestData.Now));
        Assert.That(fileUpdate.File.LifecycleStatus, Is.EqualTo(ContentLifecycleStatus.Trashed));
        var add = harness.AnalysisAdds.Single();
        Assert.That(add.Analysis.ExecutionSequence, Is.EqualTo(7));
        Assert.That(add.Analysis.Attempt, Is.Zero);
        Assert.That(add.Analysis.Status, Is.EqualTo(FileAnalysisStatus.Pending));
        Assert.That(fileUpdate.TransactionId, Is.EqualTo(add.TransactionId));
        Assert.That(harness.PlannedEvents.Single().TransactionId, Is.EqualTo(add.TransactionId));
        AssertAudit(harness, file, previous, mount);
        Assert.That(harness.Calls, Is.EqualTo(new[]
        {
            "transaction.begin", "mount.lock", "analysis.read-scoped", "file.lock-access", "file.read-access",
            "analysis.read-latest", "scan-policy.read", "file.update", "analysis.add", "analysis.event-planned",
            "analysis.audit", "save", "transaction.commit",
        }));
        Assert.That(harness.ScanPolicyReadCount, Is.EqualTo(1));
        Assert.That(dto.AnalysisPublicId, Is.EqualTo(add.Analysis.PublicId));
        Assert.That(dto.ExecutionSequence, Is.EqualTo(7));
        Assert.That(dto.Attempt, Is.Zero);
        Assert.That(harness.Transaction.CommitCount, Is.EqualTo(1));
    }

    [TestCaseSource(nameof(NotFoundCases))]
    public async Task ExecuteAsync_ShouldReturnResourceNotFound(
        ContentLifecycleStatus? lifecycleStatus,
        bool missingAnalysis,
        bool otherMount)
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File(
            status: lifecycleStatus ?? ContentLifecycleStatus.Active,
            mountId: otherMount ? 99 : 71);
        var previous = FileAnalysisTestData.Analysis(file: file, status: FileAnalysisStatus.Failed);
        if (!missingAnalysis)
        {
            harness.Seed(previous, file);
        }

        var publicId = missingAnalysis ? PublicId(600_999) : previous.PublicId;
        var mount = FileAnalysisTestData.MountContext();

        var result = await harness.Retry.ExecuteAsync(new RetryFileAnalysisCommand(mount, publicId));

        FileAnalysisTestData.Failure(result, ErrorCodes.Common.ResourceNotFound);
        Assert.That(harness.AnalysisReads, Is.EqualTo(new[] { ((long?)mount.MountId, publicId) }));
        Assert.That(harness.ScanPolicyReadCount, Is.Zero);
        harness.AssertRejectedInTransaction();
    }

    [TestCase(null, TestName = "FA-06-04 ExecuteAsync_ShouldReturnResourceNotFoundForMissingMount")]
    [TestCase(999L, TestName = "FA-06-04 ExecuteAsync_ShouldReturnResourceNotFoundForMountOfAnotherSpace")]
    public async Task ExecuteAsync_ShouldReturnResourceNotFoundWhenLockedMountIsOutOfScope(long? lockedSpaceId)
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File();
        var previous = FileAnalysisTestData.Analysis(file: file, status: FileAnalysisStatus.Failed);
        harness.Seed(previous, file);
        harness.LockedMount = lockedSpaceId is { } spaceId ? new(spaceId, MountStatus.Active) : null;

        var result = await harness.Retry.ExecuteAsync(
            new RetryFileAnalysisCommand(FileAnalysisTestData.MountContext(), previous.PublicId));

        FileAnalysisTestData.Failure(result, ErrorCodes.Common.ResourceNotFound);
        Assert.That(harness.AnalysisReads, Is.Empty);
        Assert.That(harness.FileReads, Is.Empty);
        harness.AssertRejectedInTransaction();
    }

    [TestCase(TestName = "FA-06-04 ExecuteAsync_ShouldPropagateMountLockFailure")]
    public async Task ExecuteAsync_ShouldPropagateMountLockFailure()
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File();
        var previous = FileAnalysisTestData.Analysis(file: file, status: FileAnalysisStatus.Failed);
        harness.Seed(previous, file);
        harness.TreeLockFailure = FileAnalysisTestData.Error(ErrorCodes.Common.DependencyUnavailable);

        var result = await harness.Retry.ExecuteAsync(
            new RetryFileAnalysisCommand(FileAnalysisTestData.MountContext(), previous.PublicId));

        FileAnalysisTestData.Failure(result, ErrorCodes.Common.DependencyUnavailable);
        Assert.That(harness.AnalysisReads, Is.Empty);
        harness.AssertRejectedInTransaction();
    }

    [TestCaseSource(nameof(UnavailableScopeCases))]
    public async Task ExecuteAsync_ShouldApplyLatestScopeState(
        SpaceStatus spaceStatus,
        MountStatus mountStatus,
        string expectedError)
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File();
        var previous = FileAnalysisTestData.Analysis(file: file, status: FileAnalysisStatus.Failed);
        harness.Seed(previous, file, spaceStatus, mountStatus);
        var mount = FileAnalysisTestData.MountContext();

        var result = await harness.Retry.ExecuteAsync(
            new RetryFileAnalysisCommand(mount, previous.PublicId));

        FileAnalysisTestData.Failure(result, expectedError);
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

        var mount = FileAnalysisTestData.MountContext();
        var result = await harness.Retry.ExecuteAsync(
            new RetryFileAnalysisCommand(mount, previous.PublicId));

        FileAnalysisTestData.Failure(result, ErrorCodes.FileAnalysis.InvalidState);
        Assert.That(harness.ScanPolicyReadCount, Is.Zero);
        harness.AssertRejectedInTransaction();
    }

    [TestCase(TestName = "FA-06-06 ExecuteAsync_ShouldRejectRepeatedRetryOfSameExecution")]
    public async Task ExecuteAsync_ShouldRejectRepeatedRetryOfSameExecution()
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File();
        var previous = FileAnalysisTestData.Analysis(
            file: file, type: FileAnalysisType.Metadata, status: FileAnalysisStatus.Failed, sequence: 4);
        harness.Seed(previous, file);
        var command = new RetryFileAnalysisCommand(FileAnalysisTestData.MountContext(), previous.PublicId);

        FileAnalysisTestData.Success(await harness.Retry.ExecuteAsync(command));
        var repeated = await harness.Retry.ExecuteAsync(command);

        FileAnalysisTestData.Failure(repeated, ErrorCodes.FileAnalysis.InvalidState);
        Assert.That(harness.AnalysisAdds, Has.Count.EqualTo(1));
        Assert.That(harness.Audits, Has.Count.EqualTo(1));
        Assert.That(harness.Transaction.CommitCount, Is.EqualTo(1));
        Assert.That(harness.Transaction.RollbackCount, Is.EqualTo(1));
    }

    [TestCase(TestName = "FA-06-06 ExecuteAsync_ShouldRejectExecutionCancelledWhileWaitingForLock")]
    public async Task ExecuteAsync_ShouldRejectExecutionCancelledWhileWaitingForLock()
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File(scanStatus: FileScanStatus.Failed);
        var observed = FileAnalysisTestData.Analysis(file: file, status: FileAnalysisStatus.Failed);
        var latest = FileAnalysisTestData.Analysis(
            file: file, status: FileAnalysisStatus.Failed, errorCode: ErrorCodes.FileAnalysis.ScanDisabled);
        harness.Seed(observed, file);
        harness.ScriptLatestReads(file.Id, observed.AnalysisType, latest);

        var result = await harness.Retry.ExecuteAsync(
            new RetryFileAnalysisCommand(FileAnalysisTestData.MountContext(), observed.PublicId));

        FileAnalysisTestData.Failure(result, ErrorCodes.FileAnalysis.InvalidState);
        harness.AssertRejectedInTransaction();
    }

    [TestCaseSource(nameof(MalwarePreconditionCases))]
    public async Task ExecuteAsync_ShouldRejectMalwareRetryWhenRescanIsUnavailable(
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

        var result = await harness.Retry.ExecuteAsync(
            new RetryFileAnalysisCommand(FileAnalysisTestData.MountContext(), previous.PublicId));

        FileAnalysisTestData.Failure(result, expectedError);
        Assert.That(harness.ScanPolicyReadCount, Is.EqualTo(1));
        harness.AssertRejectedInTransaction();
    }

    [TestCase(TestName = "FA-06-08 ExecuteAsync_ShouldRetryRescanOnceWithLatestFileVersion")]
    public async Task ExecuteAsync_ShouldRetryRescanOnceWithLatestFileVersion()
    {
        var harness = new FileAnalysisTestHarness();
        var original = FileAnalysisTestData.File(scanStatus: FileScanStatus.Failed, version: 8);
        var latest = FileAnalysisTestData.File(scanStatus: FileScanStatus.Failed, version: 9);
        var previous = FileAnalysisTestData.Analysis(
            file: original, type: FileAnalysisType.MalwareScan, status: FileAnalysisStatus.Failed,
            sequence: 4, attempt: 3);
        harness.Seed(previous, original);
        harness.ScriptFileReads(original.Id, FileAnalysisTestData.Access(original), FileAnalysisTestData.Access(latest));
        harness.SaveOutcomes.Enqueue(FileAnalysisTestData.Error(ErrorCodes.Common.PreconditionFailed));
        harness.SaveOutcomes.Enqueue(null);

        var result = await harness.Retry.ExecuteAsync(
            new RetryFileAnalysisCommand(FileAnalysisTestData.MountContext(), previous.PublicId));

        var dto = FileAnalysisTestData.Success(result);
        Assert.That(harness.FileUpdates.Select(item => item.ExpectedVersion), Is.EqualTo(new long[] { 8, 9 }));
        Assert.That(harness.FileUpdates.Select(item => item.File.Version), Is.EqualTo(new long[] { 9, 10 }));
        Assert.That(harness.AnalysisAdds, Has.Count.EqualTo(2));
        Assert.That(harness.PlannedEvents, Has.Count.EqualTo(2));
        Assert.That(harness.Audits, Has.Count.EqualTo(2));
        Assert.That(harness.Saves, Has.Count.EqualTo(2));
        Assert.That(harness.ScanPolicyReadCount, Is.EqualTo(2));
        Assert.That(harness.TreeLocks, Has.Count.EqualTo(2));
        Assert.That(harness.AnalysisReads, Has.Count.EqualTo(2));
        Assert.That(harness.LatestReads, Has.Count.EqualTo(2));
        Assert.That(harness.Calls.Count(call => call == "file.lock-access"), Is.EqualTo(2));
        Assert.That(harness.Calls.Skip(harness.Calls.IndexOf("transaction.rollback") + 1).Take(3),
            Is.EqualTo(new[] { "transaction.begin", "mount.lock", "analysis.read-scoped" }));
        Assert.That(harness.AuditAlerts, Is.Empty);
        Assert.That(harness.Transaction.RollbackCount, Is.EqualTo(1));
        Assert.That(harness.Transaction.CommitCount, Is.EqualTo(1));
        var committed = harness.AnalysisAdds.Last();
        Assert.That(dto.AnalysisPublicId, Is.EqualTo(committed.Analysis.PublicId));
        Assert.That(harness.Transaction.CommittedTransactionIds, Does.Contain(committed.TransactionId));
        Assert.That(harness.Transaction.RolledBackTransactionIds, Does.Contain(harness.AnalysisAdds.First().TransactionId));
    }

    [TestCase(TestName = "FA-06-09 ExecuteAsync_ShouldReturnRequestConflictAfterTwoVersionConflicts")]
    public async Task ExecuteAsync_ShouldReturnRequestConflictAfterTwoVersionConflicts()
    {
        var harness = new FileAnalysisTestHarness();
        var original = FileAnalysisTestData.File(scanStatus: FileScanStatus.Failed, version: 8);
        var latest = FileAnalysisTestData.File(scanStatus: FileScanStatus.Failed, version: 9);
        var previous = FileAnalysisTestData.Analysis(
            file: original, type: FileAnalysisType.MalwareScan, status: FileAnalysisStatus.Failed);
        harness.Seed(previous, original);
        harness.ScriptFileReads(original.Id, FileAnalysisTestData.Access(original), FileAnalysisTestData.Access(latest));
        harness.SaveOutcomes.Enqueue(FileAnalysisTestData.Error(ErrorCodes.Common.PreconditionFailed));
        harness.SaveOutcomes.Enqueue(FileAnalysisTestData.Error(ErrorCodes.Common.PreconditionFailed));

        var result = await harness.Retry.ExecuteAsync(
            new RetryFileAnalysisCommand(FileAnalysisTestData.MountContext(), previous.PublicId));

        FileAnalysisTestData.Failure(result, ErrorCodes.Common.RequestConflict);
        Assert.That(harness.Saves, Has.Count.EqualTo(2));
        Assert.That(harness.FileUpdates, Has.Count.EqualTo(2));
        Assert.That(harness.AnalysisAdds, Has.Count.EqualTo(2));
        Assert.That(harness.Transaction.RollbackCount, Is.EqualTo(2));
        Assert.That(harness.Transaction.CommitCount, Is.Zero);
        Assert.That(harness.ScanPolicyReadCount, Is.EqualTo(2));
        Assert.That(harness.CommittedCalls, Is.Empty);
        Assert.That(harness.AuditAlerts, Is.Empty);
    }

    [TestCase(TestName = "FA-06-12 ExecuteAsync_ShouldDiscardRetryAuditWhenTheNextTransactionCannotBegin")]
    public async Task ExecuteAsync_ShouldDiscardRetryAuditWhenTheNextTransactionCannotBegin()
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File(scanStatus: FileScanStatus.Failed);
        var previous = FileAnalysisTestData.Analysis(
            file: file, type: FileAnalysisType.MalwareScan, status: FileAnalysisStatus.Failed);
        harness.Seed(previous, file);
        harness.SaveOutcomes.Enqueue(FileAnalysisTestData.Error(ErrorCodes.Common.PreconditionFailed));
        harness.Transaction.FaultAt = (2, TransactionFault.BeginUnavailable);

        var result = await harness.Retry.ExecuteAsync(
            new RetryFileAnalysisCommand(FileAnalysisTestData.MountContext(), previous.PublicId));

        FileAnalysisTestData.Failure(result, ErrorCodes.Common.DependencyUnavailable);
        Assert.That(harness.Audits.Single().TransactionId, Is.EqualTo(harness.Transaction.RolledBackTransactionIds.Single()));
        Assert.That(harness.Transaction.CommitCount, Is.Zero);
        Assert.That(harness.AuditAlerts, Is.Empty);
        Assert.That(harness.UnconfirmedCommits, Is.Empty);
    }

    [TestCase(TestName = "FA-06-10 ExecuteAsync_ShouldReturnInvalidStateWhenSequenceKeyConflictsOnSave")]
    public async Task ExecuteAsync_ShouldReturnInvalidStateWhenSequenceKeyConflictsOnSave()
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File(scanStatus: FileScanStatus.Failed, version: 8);
        var previous = FileAnalysisTestData.Analysis(
            file: file, type: FileAnalysisType.MalwareScan, status: FileAnalysisStatus.Failed);
        harness.Seed(previous, file);
        harness.SaveOutcomes.Enqueue(FileAnalysisTestData.Error(ErrorCodes.FileAnalysis.InvalidState));

        var result = await harness.Retry.ExecuteAsync(
            new RetryFileAnalysisCommand(FileAnalysisTestData.MountContext(), previous.PublicId));

        FileAnalysisTestData.Failure(result, ErrorCodes.FileAnalysis.InvalidState);
        Assert.That(harness.Saves, Has.Count.EqualTo(1));
        Assert.That(harness.Transaction.RollbackCount, Is.EqualTo(1));
        Assert.That(harness.CommittedCalls, Is.Empty);
        Assert.That(harness.AuditAlerts, Is.Empty);
    }

    [TestCase(TestName = "FA-06-10 ExecuteAsync_ShouldRollbackDuplicateRetryWithoutVersionRetry")]
    public async Task ExecuteAsync_ShouldRollbackDuplicateRetryWithoutVersionRetry()
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File(scanStatus: FileScanStatus.Failed, version: 8);
        var previous = FileAnalysisTestData.Analysis(
            file: file, type: FileAnalysisType.MalwareScan, status: FileAnalysisStatus.Failed);
        harness.Seed(previous, file);
        harness.AnalysisAddFailure = FileAnalysisTestData.Error(ErrorCodes.FileAnalysis.InvalidState);

        var result = await harness.Retry.ExecuteAsync(
            new RetryFileAnalysisCommand(FileAnalysisTestData.MountContext(), previous.PublicId));

        FileAnalysisTestData.Failure(result, ErrorCodes.FileAnalysis.InvalidState);
        Assert.That(harness.AnalysisAdds, Has.Count.EqualTo(1));
        Assert.That(harness.FileUpdates, Has.Count.EqualTo(1));
        Assert.That(harness.Saves, Is.Empty);
        Assert.That(harness.Transaction.RollbackCount, Is.EqualTo(1));
        Assert.That(harness.Transaction.CommitCount, Is.Zero);
        Assert.That(harness.ScanPolicyReadCount, Is.EqualTo(1));
        Assert.That(harness.RolledBackCalls, Does.Contain("file.update"));
        Assert.That(harness.RolledBackCalls, Does.Contain("analysis.add"));
    }

    [TestCase(TestName = "FA-06-11 ExecuteAsync_ShouldRollbackRescanWhenPlannedEventSaveFails")]
    public async Task ExecuteAsync_ShouldRollbackRescanWhenPlannedEventSaveFails()
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File(scanStatus: FileScanStatus.Failed, version: 8);
        var previous = FileAnalysisTestData.Analysis(
            file: file, type: FileAnalysisType.MalwareScan, status: FileAnalysisStatus.Failed);
        harness.Seed(previous, file);
        harness.SaveOutcomes.Enqueue(FileAnalysisTestData.Error(ErrorCodes.Common.DependencyUnavailable));

        var result = await harness.Retry.ExecuteAsync(
            new RetryFileAnalysisCommand(FileAnalysisTestData.MountContext(), previous.PublicId));

        FileAnalysisTestData.Failure(result, ErrorCodes.Common.DependencyUnavailable);
        Assert.That(harness.FileUpdates, Has.Count.EqualTo(1));
        Assert.That(harness.AnalysisAdds, Has.Count.EqualTo(1));
        Assert.That(harness.PlannedEvents, Has.Count.EqualTo(1));
        Assert.That(harness.Saves, Has.Count.EqualTo(1));
        Assert.That(harness.Transaction.CommitCount, Is.Zero);
        Assert.That(harness.Transaction.RollbackCount, Is.EqualTo(1));
        Assert.That(harness.RolledBackCalls, Does.Contain("file.update"));
        Assert.That(harness.RolledBackCalls, Does.Contain("analysis.add"));
        Assert.That(harness.RolledBackCalls, Does.Contain("analysis.event-planned"));
        Assert.That(harness.AuditAlerts, Is.EqualTo(new[]
        {
            new RecordedAuditAlert(FileAnalysisAuditKind.Retry, file.PublicId,
                harness.AnalysisAdds.Single().Analysis.PublicId, ErrorCodes.Common.DependencyUnavailable),
        }));
    }

    private static void AssertAudit(
        FileAnalysisTestHarness harness,
        ContentFile file,
        FileAnalysis previous,
        AuthorizedMountContext mount)
    {
        var audit = harness.Audits.Single().Audit;
        var created = harness.AnalysisAdds.Single().Analysis;
        Assert.That(audit.FilePublicId, Is.EqualTo(file.PublicId));
        Assert.That(audit.MountPublicId, Is.EqualTo(PublicId(300_000 + file.MountId)));
        Assert.That(audit.AnalysisType, Is.EqualTo(previous.AnalysisType));
        Assert.That(audit.OccurredAt, Is.EqualTo(created.CreatedAt));
        Assert.That(audit.PreviousAnalysisPublicId, Is.EqualTo(previous.PublicId));
        Assert.That(audit.NewAnalysisPublicId, Is.EqualTo(created.PublicId));
        Assert.That(audit.SpaceId, Is.EqualTo(mount.Space.SpaceId));
        Assert.That(audit.SpacePublicId, Is.EqualTo(mount.Space.SpacePublicId));
        Assert.That(audit.Actor.UserId, Is.EqualTo(mount.Space.UserId));
        Assert.That(audit.Actor.ActorType, Is.EqualTo(mount.Space.ActorType));
        Assert.That(audit.Reason, Is.Null);
        Assert.That(harness.AuditAlerts, Is.Empty);
        Assert.That(harness.Audits.Single().TransactionId,
            Is.EqualTo(harness.AnalysisAdds.Single().TransactionId));
    }

    private static IEnumerable<TestCaseData> InvalidCommands()
    {
        var mount = FileAnalysisTestData.MountContext();
        yield return new TestCaseData(new RetryFileAnalysisCommand(null!, PublicId(600_501)),
                ErrorCodes.Mount.AuthorizationContextRequired, nameof(RetryFileAnalysisCommand.Mount))
            .SetName("FA-06-01 ExecuteAsync_ShouldReturnValidationErrorForMissingMount");
        foreach (var (id, index) in FileAnalysisTestData.InvalidPublicIds().Select((id, index) => (id, index)))
        {
            yield return new TestCaseData(new RetryFileAnalysisCommand(mount, id),
                    ErrorCodes.Content.InvalidReference, nameof(RetryFileAnalysisCommand.AnalysisPublicId))
                .SetName($"FA-06-01 ExecuteAsync_ShouldReturnValidationErrorForAnalysisPublicId_{index + 1}");
        }
    }

    private static IEnumerable<TestCaseData> LatestNonMalwareCases()
    {
        foreach (var type in new[] { FileAnalysisType.Metadata, FileAnalysisType.Thumbnail })
        {
            foreach (var status in new[] { FileAnalysisStatus.Failed, FileAnalysisStatus.Partial })
            {
                yield return new TestCaseData(type, status)
                    .SetName($"FA-06-02 ExecuteAsync_ShouldPlanLatest{type}{status}Retry");
            }
        }
    }

    private static IEnumerable<TestCaseData> NotFoundCases()
    {
        yield return new TestCaseData(null, true, false)
            .SetName("FA-06-04 ExecuteAsync_ShouldReturnResourceNotFoundForMissingAnalysis");
        yield return new TestCaseData(null, false, true)
            .SetName("FA-06-04 ExecuteAsync_ShouldReturnResourceNotFoundForOtherMount");
        yield return new TestCaseData(ContentLifecycleStatus.Purging, false, false)
            .SetName("FA-06-04 ExecuteAsync_ShouldReturnResourceNotFoundForPurgingFile");
        yield return new TestCaseData(ContentLifecycleStatus.Purged, false, false)
            .SetName("FA-06-04 ExecuteAsync_ShouldReturnResourceNotFoundForPurgedFile");
    }

    private static IEnumerable<TestCaseData> UnavailableScopeCases()
    {
        yield return new TestCaseData(SpaceStatus.Archived, MountStatus.Active, ErrorCodes.Space.Archived)
            .SetName("FA-06-05 ExecuteAsync_ShouldReturnSpaceArchived");
        yield return new TestCaseData(SpaceStatus.Active, MountStatus.Archived, ErrorCodes.Mount.Archived)
            .SetName("FA-06-05 ExecuteAsync_ShouldReturnMountArchived");
        yield return new TestCaseData(SpaceStatus.Deleting, MountStatus.Active, ErrorCodes.Common.ResourceNotFound)
            .SetName("FA-06-05 ExecuteAsync_ShouldReturnNotFoundForDeletingSpace");
        yield return new TestCaseData(SpaceStatus.Deleted, MountStatus.Active, ErrorCodes.Common.ResourceNotFound)
            .SetName("FA-06-05 ExecuteAsync_ShouldReturnNotFoundForDeletedSpace");
    }

    private static IEnumerable<TestCaseData> IneligibleCases()
    {
        yield return new TestCaseData(FileAnalysisStatus.Failed, FileAnalysisTestData.ProviderFailed, true)
            .SetName("FA-06-06 ExecuteAsync_ShouldRejectSupersededExecution");
        foreach (var status in new[] { FileAnalysisStatus.Pending, FileAnalysisStatus.Processing, FileAnalysisStatus.Completed })
        {
            yield return new TestCaseData(status, null, false)
                .SetName($"FA-06-06 ExecuteAsync_ShouldReject{status}Execution");
        }

        foreach (var code in new[] { ErrorCodes.FileAnalysis.ScanDisabled, FileAnalysisTestData.TargetUnavailable })
        {
            yield return new TestCaseData(FileAnalysisStatus.Failed, code, false)
                .SetName($"FA-06-06 ExecuteAsync_ShouldReject{code}");
        }
    }

    private static IEnumerable<TestCaseData> MalwarePreconditionCases()
    {
        yield return new TestCaseData(false, FileScanStatus.Failed, ErrorCodes.FileAnalysis.ScanDisabled)
            .SetName("FA-06-07 ExecuteAsync_ShouldRejectWhenScanDisabled");
        foreach (var status in new[] { FileScanStatus.Pending, FileScanStatus.Passed, FileScanStatus.Malicious, FileScanStatus.Skipped })
        {
            yield return new TestCaseData(true, status, ErrorCodes.File.InvalidStatus)
                .SetName($"FA-06-07 ExecuteAsync_ShouldReject{status}File");
        }
    }

    private static Guid PublicId(long value) =>
        global::CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots.PublicId(value);
}
