using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.UseCases.FileAnalyses.Planning;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using ContentFile = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Core.Tests.UseCases.FileAnalyses;

public sealed class PlanFileAnalysesUseCaseTests
{
    public enum UnavailableTarget
    {
        Missing = 1,
        Purging,
        Purged,
        DeletingSpace,
        DeletedSpace,
    }
    [TestCase(TestName ="FA-01-NULL ExecuteAsync_ShouldThrowArgumentNullException")]
    public void ExecuteAsync_ShouldThrowArgumentNullException()
    {
        var harness = new FileAnalysisTestHarness();

        Assert.ThrowsAsync<ArgumentNullException>(async () => await harness.Plan.ExecuteAsync(null!));

        harness.AssertNoDependencyCalls();
    }

    [TestCaseSource(nameof(InvalidCommands))]
    public async Task ExecuteAsync_ShouldReturnContentInvalidReference(Guid filePublicId)
    {
        var harness = new FileAnalysisTestHarness();

        var result = await harness.Plan.ExecuteAsync(new PlanFileAnalysesCommand(filePublicId));

        FileAnalysisTestData.Failure(result, ErrorCodes.Content.InvalidReference,
            nameof(PlanFileAnalysesCommand.FilePublicId));
        harness.AssertNoDependencyCalls();
    }

    [TestCaseSource(nameof(InitialPlanCases))]
    public async Task ExecuteAsync_ShouldPlanInitialAnalyses(
        ContentFile file,
        SpaceStatus spaceStatus,
        MountStatus mountStatus,
        bool scanEnabled,
        FileAnalysisType[] expectedTypes,
        bool expectedSkipped,
        bool expectFileUpdate)
    {
        var harness = new FileAnalysisTestHarness();
        harness.ScanPolicy = FileAnalysisTestData.ScanPolicy(scanEnabled);
        harness.SeedFile(file, spaceStatus, mountStatus);

        var result = await harness.Plan.ExecuteAsync(new PlanFileAnalysesCommand(file.PublicId));

        var dto = FileAnalysisTestData.Success(result);
        Assert.That(dto.PlannedTypes, Is.EqualTo(expectedTypes));
        Assert.That(dto.MalwareScanSkipped, Is.EqualTo(expectedSkipped));
        Assert.That(harness.AdminFileReads, Is.EqualTo(new[] { file.PublicId }));
        Assert.That(harness.FileReads, Is.EqualTo(new[] { file.Id }));
        Assert.That(harness.ExistingTypesReads, Is.EqualTo(new[] { file.Id }));
        Assert.That(harness.AnalysisAdds.Select(item => item.Analysis.AnalysisType), Is.EqualTo(expectedTypes));
        Assert.That(harness.AnalysisAdds.Select(item => item.Analysis.ExecutionSequence), Is.All.EqualTo(1));
        Assert.That(harness.AnalysisAdds.Select(item => item.Analysis.Attempt), Is.All.EqualTo(0));
        Assert.That(harness.AnalysisAdds.Select(item => item.Analysis.Status), Is.All.EqualTo(FileAnalysisStatus.Pending));
        Assert.That(harness.AnalysisAdds.Select(item => item.Analysis.CreatedAt), Is.All.EqualTo(FileAnalysisTestData.Now));
        Assert.That(harness.AnalysisAdds.Select(item => item.Analysis.FileId), Is.All.EqualTo(file.Id));
        Assert.That(harness.AnalysisAdds.Select(item => item.Analysis.SpaceId), Is.All.EqualTo(file.SpaceId));
        Assert.That(harness.AnalysisAdds.Select(item => item.Analysis.MountId), Is.All.EqualTo(file.MountId));
        foreach (var add in harness.AnalysisAdds)
        {
            var settings = harness.Settings.Executors[add.Analysis.AnalysisType];
            Assert.That(add.Analysis.SchemaVersion, Is.EqualTo(settings.SchemaVersion));
            Assert.That(add.Analysis.Provider, Is.EqualTo(settings.Provider));
            Assert.That(add.Analysis.ModelVersion, Is.EqualTo(settings.ModelVersion));
            Assert.That(add.Analysis.PublicId.Version, Is.EqualTo(7));
        }

        Assert.That(harness.PlannedEvents.Select(item => item.AnalysisPublicId),
            Is.EqualTo(harness.AnalysisAdds.Select(item => item.Analysis.PublicId)));
        Assert.That(harness.PlannedEvents.Select(item => item.AnalysisType), Is.EqualTo(expectedTypes));
        Assert.That(harness.PlannedEvents.Select(item => item.AvailableAt), Is.All.EqualTo(FileAnalysisTestData.Now));
        var save = harness.Saves.Single();
        Assert.That(harness.AnalysisAdds.Select(item => item.TransactionId), Is.All.EqualTo(save.TransactionId));
        Assert.That(harness.PlannedEvents.Select(item => item.TransactionId), Is.All.EqualTo(save.TransactionId));
        Assert.That(harness.Transaction.CommittedTransactionIds, Is.EqualTo(new[] { save.TransactionId }));
        Assert.That(harness.Transaction.CommitCount, Is.EqualTo(1));
        Assert.That(harness.Transaction.RollbackCount, Is.Zero);
        if (expectFileUpdate)
        {
            var update = harness.FileUpdates.Single();
            Assert.That(update.ExpectedVersion, Is.EqualTo(file.Version));
            Assert.That(update.File.Version, Is.EqualTo(file.Version + 1));
            Assert.That(update.File.ScanStatus, Is.EqualTo(FileScanStatus.Skipped));
            Assert.That(update.File.UpdatedAt, Is.EqualTo(FileAnalysisTestData.Now));
            Assert.That(update.TransactionId, Is.EqualTo(save.TransactionId));
        }
        else
        {
            Assert.That(harness.FileUpdates, Is.Empty);
        }
    }

    [TestCase(TestName ="FA-01-05 ExecuteAsync_ShouldPreserveHistoryAndMakeRepeatedPlanningIdempotent")]
    public async Task ExecuteAsync_ShouldPreserveHistoryAndMakeRepeatedPlanningIdempotent()
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File();
        var metadata = FileAnalysisTestData.Analysis(
            type: FileAnalysisType.Metadata, status: FileAnalysisStatus.Failed, file: file);
        harness.Seed(metadata, file);

        var first = await harness.Plan.ExecuteAsync(new PlanFileAnalysesCommand(file.PublicId));

        var firstDto = FileAnalysisTestData.Success(first);
        Assert.That(firstDto.PlannedTypes, Is.EqualTo(new[] { FileAnalysisType.MalwareScan }));
        Assert.That(firstDto.MalwareScanSkipped, Is.False);
        var add = harness.AnalysisAdds.Single();
        Assert.That(add.Analysis.AnalysisType, Is.EqualTo(FileAnalysisType.MalwareScan));
        Assert.That(add.Analysis.ExecutionSequence, Is.EqualTo(1));
        Assert.That(harness.AnalysisUpdates, Is.Empty);
        Assert.That(harness.PlannedEvents, Has.Count.EqualTo(1));
        Assert.That(harness.Saves, Has.Count.EqualTo(1));
        Assert.That(harness.Transaction.CommitCount, Is.EqualTo(1));

        var second = await harness.Plan.ExecuteAsync(new PlanFileAnalysesCommand(file.PublicId));

        var secondDto = FileAnalysisTestData.Success(second);
        Assert.That(secondDto.PlannedTypes, Is.Empty);
        Assert.That(secondDto.MalwareScanSkipped, Is.False);
        Assert.That(harness.AnalysisAdds, Has.Count.EqualTo(1));
        Assert.That(harness.PlannedEvents, Has.Count.EqualTo(1));
        Assert.That(harness.Saves, Has.Count.EqualTo(1));
        Assert.That(harness.Transaction.CommitCount, Is.EqualTo(1));
    }

    [TestCaseSource(nameof(NoopTargetCases))]
    public async Task ExecuteAsync_ShouldReturnEmptyPlanForUnavailableTargets(
        UnavailableTarget target,
        Guid filePublicId)
    {
        var harness = new FileAnalysisTestHarness();
        switch (target)
        {
            case UnavailableTarget.Missing:
                break;
            case UnavailableTarget.Purging:
                harness.SeedFile(FileAnalysisTestData.File(status: ContentLifecycleStatus.Purging));
                break;
            case UnavailableTarget.Purged:
                harness.SeedFile(FileAnalysisTestData.File(status: ContentLifecycleStatus.Purged));
                break;
            case UnavailableTarget.DeletingSpace:
                harness.SeedFile(FileAnalysisTestData.File(), spaceStatus: SpaceStatus.Deleting);
                break;
            case UnavailableTarget.DeletedSpace:
                harness.SeedFile(FileAnalysisTestData.File(), spaceStatus: SpaceStatus.Deleted);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(target), target, null);
        }

        var result = await harness.Plan.ExecuteAsync(new PlanFileAnalysesCommand(filePublicId));

        var dto = FileAnalysisTestData.Success(result);
        Assert.That(dto.PlannedTypes, Is.Empty);
        Assert.That(dto.MalwareScanSkipped, Is.False);
        Assert.That(harness.ScanPolicyReadCount, Is.Zero);
        harness.AssertNoWrites();
        Assert.That(harness.Transaction.TransactionIds, Is.Empty);
    }

    [TestCase(TestName ="FA-01-07 ExecuteAsync_ShouldRollbackRegistrationConflictAndSucceedOnRetry")]
    public async Task ExecuteAsync_ShouldRollbackRegistrationConflictAndSucceedOnRetry()
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File(scanStatus: FileScanStatus.Skipped);
        harness.SeedFile(file);
        harness.ScriptExistingTypes(
            file.Id,
            new HashSet<FileAnalysisType>(),
            new HashSet<FileAnalysisType> { FileAnalysisType.Metadata });
        harness.AnalysisAddFailure = FileAnalysisTestData.Error(ErrorCodes.FileAnalysis.InvalidState);

        var first = await harness.Plan.ExecuteAsync(new PlanFileAnalysesCommand(file.PublicId));

        FileAnalysisTestData.Failure(first, ErrorCodes.FileAnalysis.InvalidState);
        Assert.That(harness.Transaction.CommitCount, Is.Zero);
        Assert.That(harness.Transaction.RollbackCount, Is.EqualTo(1));
        Assert.That(harness.AnalysisAdds, Has.Count.EqualTo(1));
        Assert.That(harness.PlannedEvents, Is.Empty);
        var attemptedAdds = harness.AnalysisAdds.Count;
        var attemptedEvents = harness.PlannedEvents.Count;

        var second = await harness.Plan.ExecuteAsync(new PlanFileAnalysesCommand(file.PublicId));

        var dto = FileAnalysisTestData.Success(second);
        Assert.That(dto.PlannedTypes, Is.Empty);
        Assert.That(dto.MalwareScanSkipped, Is.False);
        Assert.That(harness.AnalysisAdds, Has.Count.EqualTo(attemptedAdds));
        Assert.That(harness.PlannedEvents, Has.Count.EqualTo(attemptedEvents));
        Assert.That(harness.Transaction.CommitCount, Is.Zero);
    }

    [TestCase(TestName ="FA-01-08 ExecuteAsync_ShouldRetryPlanningWithLatestFileVersion")]
    public async Task ExecuteAsync_ShouldRetryPlanningWithLatestFileVersion()
    {
        var harness = new FileAnalysisTestHarness();
        var original = FileAnalysisTestData.File(version: 7);
        var latest = FileAnalysisTestData.File(version: 8);
        harness.ScanPolicy = FileAnalysisTestData.ScanPolicy(enabled: false);
        harness.SeedFile(original);
        harness.SaveOutcomes.Enqueue(FileAnalysisTestData.Error(ErrorCodes.Common.PreconditionFailed));
        harness.SaveOutcomes.Enqueue(null);

        var first = await harness.Plan.ExecuteAsync(new PlanFileAnalysesCommand(original.PublicId));

        FileAnalysisTestData.Failure(first, ErrorCodes.Common.PreconditionFailed);
        Assert.That(harness.FileUpdates.Single().ExpectedVersion, Is.EqualTo(7));
        Assert.That(harness.Transaction.RollbackCount, Is.EqualTo(1));
        Assert.That(harness.Transaction.CommitCount, Is.Zero);
        Assert.That(harness.AnalysisAdds, Has.Count.EqualTo(1));
        Assert.That(harness.PlannedEvents, Has.Count.EqualTo(1));

        harness.SeedFile(latest);
        var second = await harness.Plan.ExecuteAsync(new PlanFileAnalysesCommand(original.PublicId));

        var dto = FileAnalysisTestData.Success(second);
        Assert.That(dto.PlannedTypes, Is.EqualTo(new[] { FileAnalysisType.Metadata }));
        Assert.That(dto.MalwareScanSkipped, Is.True);
        Assert.That(harness.FileUpdates.Select(item => item.ExpectedVersion), Is.EqualTo(new long[] { 7, 8 }));
        Assert.That(harness.FileUpdates.Select(item => item.File.Version), Is.EqualTo(new long[] { 8, 9 }));
        Assert.That(harness.FileUpdates.Select(item => item.File.ScanStatus), Is.All.EqualTo(FileScanStatus.Skipped));
        Assert.That(harness.AnalysisAdds, Has.Count.EqualTo(2));
        Assert.That(harness.PlannedEvents, Has.Count.EqualTo(2));
        Assert.That(harness.Saves, Has.Count.EqualTo(2));
        Assert.That(harness.Transaction.CommitCount, Is.EqualTo(1));
        Assert.That(harness.Transaction.RollbackCount, Is.EqualTo(1));
        var committedSave = harness.Saves.Last();
        Assert.That(harness.AnalysisAdds.Last().TransactionId, Is.EqualTo(committedSave.TransactionId));
        Assert.That(harness.PlannedEvents.Last().TransactionId, Is.EqualTo(committedSave.TransactionId));
        Assert.That(harness.FileUpdates.Last().TransactionId, Is.EqualTo(committedSave.TransactionId));
    }

    [TestCase(TestName ="FA-01-09 ExecuteAsync_ShouldNotChangeScanWhenAllTypesAlreadyExist")]
    public async Task ExecuteAsync_ShouldNotChangeScanWhenAllTypesAlreadyExist()
    {
        var harness = new FileAnalysisTestHarness();
        var file = FileAnalysisTestData.File();
        var malware = FileAnalysisTestData.Analysis(id: 501, file: file);
        var metadata = FileAnalysisTestData.Analysis(id: 502, type: FileAnalysisType.Metadata, file: file);
        harness.Seed(malware, file);
        harness.Seed(metadata);
        harness.ScanPolicy = FileAnalysisTestData.ScanPolicy(enabled: false);

        var result = await harness.Plan.ExecuteAsync(new PlanFileAnalysesCommand(file.PublicId));

        var dto = FileAnalysisTestData.Success(result);
        Assert.That(dto.PlannedTypes, Is.Empty);
        Assert.That(dto.MalwareScanSkipped, Is.False);
        Assert.That(harness.ScanPolicyReadCount, Is.Zero);
        harness.AssertNoWrites();
        Assert.That(harness.Transaction.TransactionIds, Is.Empty);
    }

    private static IEnumerable<TestCaseData> InvalidCommands() =>
        FileAnalysisTestData.InvalidPublicIds().Select((id, index) =>
            new TestCaseData(id).SetName($"FA-01-01 ExecuteAsync_ShouldReturnContentInvalidReference {index + 1}"));

    private static IEnumerable<TestCaseData> InitialPlanCases()
    {
        yield return new TestCaseData(
                FileAnalysisTestData.File(), SpaceStatus.Active, MountStatus.Active, true,
                new[] { FileAnalysisType.MalwareScan, FileAnalysisType.Metadata }, false, false)
            .SetName("FA-01-02 ExecuteAsync_ShouldPlanMalwareScanAndMetadata");
        yield return new TestCaseData(
                FileAnalysisTestData.File(status: ContentLifecycleStatus.Trashed, scanStatus: FileScanStatus.Skipped, sizeBytes: 0),
                SpaceStatus.Archived, MountStatus.Archived, true,
                new[] { FileAnalysisType.Metadata }, false, false)
            .SetName("FA-01-03 ExecuteAsync_ShouldPlanOnlyMetadataForArchivedTrashedFile");
        yield return new TestCaseData(
                FileAnalysisTestData.File(version: 7), SpaceStatus.Active, MountStatus.Active, false,
                new[] { FileAnalysisType.Metadata }, true, true)
            .SetName("FA-01-04 ExecuteAsync_ShouldSkipScanAndPlanMetadata");
    }

    private static IEnumerable<TestCaseData> NoopTargetCases()
    {
        yield return new TestCaseData(UnavailableTarget.Missing, PublicId(450_999))
            .SetName("FA-01-06 ExecuteAsync_ShouldReturnEmptyPlanForMissingFile");
        yield return new TestCaseData(UnavailableTarget.Purging, PublicId(450_101))
            .SetName("FA-01-06 ExecuteAsync_ShouldReturnEmptyPlanForPurgingFile");
        yield return new TestCaseData(UnavailableTarget.Purged, PublicId(450_101))
            .SetName("FA-01-06 ExecuteAsync_ShouldReturnEmptyPlanForPurgedFile");
        yield return new TestCaseData(UnavailableTarget.DeletingSpace, PublicId(450_101))
            .SetName("FA-01-06 ExecuteAsync_ShouldReturnEmptyPlanForDeletingSpace");
        yield return new TestCaseData(UnavailableTarget.DeletedSpace, PublicId(450_101))
            .SetName("FA-01-06 ExecuteAsync_ShouldReturnEmptyPlanForDeletedSpace");
    }
}
