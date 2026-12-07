using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.Domain.TrashOperations;
using CloudSharp.Core.UseCases.Contents.Dtos;
using CloudSharp.Core.UseCases.Trash;
using CloudSharp.Core.UseCases.Trash.TrashRequests;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using static CloudSharp.Core.Tests.UseCases.Files.FileTestData;
using static CloudSharp.Core.Tests.UseCases.Folders.FolderTestData;

namespace CloudSharp.Core.Tests.UseCases.Trash.TrashRequests;

[TestFixture]
public class RequestTrashUseCaseTests
{
    private const long OtherMountId = 302;

    [Test]
    public async Task ExecuteAsync_ShouldQueueFolderAndStageOnlyItsRoot()
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var root = Snapshot(101);
        var child = StoredFile(parent: root, status: ContentLifecycleStatus.Trashing);
        harness.SeedFolders(root);
        harness.Files.Seed(child);
        harness.Operations.Seed(TrashTestData.Operation(TrashTestData.Target(child), child.File.Id,
            status: TrashOperationStatus.Failed));
        var target = TrashTestData.Target(root);

        // Act
        var result = await harness.RequestTrash.ExecuteAsync(new RequestTrashCommand(harness.Context, target));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        var added = harness.Operations.Adds.Single();
        Assert.That(result.Value.OperationPublicId, Is.EqualTo(added.PublicId));
        Assert.That(result.Value.OperationType, Is.EqualTo(TrashOperationType.Trash));
        Assert.That(result.Value.Status, Is.EqualTo(TrashOperationStatus.Pending));
        Assert.That(result.Value.Target, Is.EqualTo(target));
        Assert.That(result.Value.ProcessedCount, Is.Zero);
        Assert.That(added.RequestedByUserId, Is.EqualTo(harness.Context.Space.UserId));
        Assert.That(added.TargetEntryId, Is.EqualTo(root.Folder.Id));
        Assert.That(harness.Locks, Is.EqualTo(new[] { (MountId, ContentTreeLockMode.Exclusive, 0) }));

        var update = harness.FolderUpdates.Single();
        Assert.That(update.Entry.Id, Is.EqualTo(root.Folder.Id));
        Assert.That(update.Entry.Status, Is.EqualTo(ContentLifecycleStatus.Trashing));
        Assert.That(update.Entry.TrashOperationId, Is.EqualTo(TrashTestData.NewOperationId));
        Assert.That(update.ExpectedVersion, Is.EqualTo(root.Folder.Version));
        Assert.That(harness.FileUpdates, Is.Empty);
        Assert.That(harness.Operations.EarlierChecks, Is.Empty);
        Assert.That(harness.Effects.Events,
            Is.EqualTo(new[] { (TrashOperationEventKind.TrashOperationRequested, added.PublicId) }));
        Assert.That(harness.Effects.Audits,
            Is.EqualTo(new[] { (added.PublicId, (long?)harness.Context.Space.UserId, (string?)null) }));
        Assert.That(harness.WritesAtSave, Is.EqualTo(new[] { (1, 0, 1, 1, 1) }));
        Assert.That(harness.Transaction.CommitCount, Is.EqualTo(1));
    }

    [Test]
    public async Task ExecuteAsync_ShouldQueueFileUnderASharedLock()
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var parent = Snapshot(101);
        var file = StoredFile(parent: parent);
        harness.SeedFolders(parent);
        harness.Files.Seed(file);

        // Act
        var result = await harness.RequestTrash.ExecuteAsync(new(harness.Context, TrashTestData.Target(file)));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        var added = harness.Operations.Adds.Single();
        Assert.That(result.Value.OperationPublicId, Is.EqualTo(added.PublicId));
        Assert.That(added.TargetEntryId, Is.EqualTo(file.File.Id));
        Assert.That(harness.Locks, Is.EqualTo(new[] { (MountId, ContentTreeLockMode.Shared, 0) }));
        var update = harness.FileUpdates.Single();
        Assert.That(update.Entry.LifecycleStatus, Is.EqualTo(ContentLifecycleStatus.Trashing));
        Assert.That(update.Entry.TrashOperationId, Is.EqualTo(TrashTestData.NewOperationId));
        Assert.That(update.ExpectedVersion, Is.EqualTo(file.File.Version));
        Assert.That(harness.FolderUpdates, Is.Empty);
        Assert.That(harness.WritesAtSave, Is.EqualTo(new[] { (1, 0, 1, 1, 1) }));
        Assert.That(harness.Transaction.CommitCount, Is.EqualTo(1));
    }

    [TestCaseSource(nameof(TargetsOutsideTheMount))]
    public async Task ExecuteAsync_ShouldReturnNotFoundForATargetOutsideTheMount(TrashTarget target)
    {
        // Arrange
        var harness = new TrashWriteHarness();
        harness.SeedFolders(Snapshot(101));
        harness.Files.Seed(StoredFile());
        harness.Files.Seed(StoredFile(802, mountId: OtherMountId));

        // Act
        var result = await harness.RequestTrash.ExecuteAsync(new(harness.Context, target));

        // Assert
        AssertError(result, ErrorCodes.Common.ResourceNotFound);
        harness.AssertNoWrites();
    }

    [Test]
    public async Task ExecuteAsync_ShouldReturnExistingUnfinishedOperationWithoutWrites()
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var file = StoredFile(status: ContentLifecycleStatus.Trashing);
        harness.Files.Seed(file);
        var operation = TrashTestData.Operation(TrashTestData.Target(file), file.File.Id,
            status: TrashOperationStatus.Failed) with { LastErrorCode = ErrorCodes.Trash.RetryExhausted };
        harness.Operations.Seed(operation);

        // Act
        var result = await harness.RequestTrash.ExecuteAsync(new(harness.Context, operation.Target));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value.OperationPublicId, Is.EqualTo(operation.PublicId));
        Assert.That(result.Value.Status, Is.EqualTo(TrashOperationStatus.Failed));
        Assert.That(result.Value.LastErrorCode, Is.EqualTo(ErrorCodes.Trash.RetryExhausted));
        harness.AssertNoWrites();
    }

    [TestCase(SpaceStatus.Archived, MountStatus.Active, ErrorCodes.Space.Archived)]
    [TestCase(SpaceStatus.Active, MountStatus.Archived, ErrorCodes.Mount.Archived)]
    public async Task ExecuteAsync_ShouldRejectARecentlyArchivedScope(
        SpaceStatus spaceStatus, MountStatus mountStatus, string code)
    {
        // Arrange
        var harness = new TrashWriteHarness(spaceStatus) { CurrentMountStatus = mountStatus };
        var folder = Snapshot(101);
        harness.Folders.Seed(folder);

        // Act
        var result = await harness.RequestTrash.ExecuteAsync(new(harness.Context, TrashTestData.Target(folder)));

        // Assert
        AssertError(result, code);
        Assert.That(harness.Folders.Reads, Is.Empty);
        harness.AssertNoWrites();
        Assert.That(harness.Transaction.RollbackCount, Is.EqualTo(1));
    }

    [TestCase(ContentLifecycleStatus.Trashed, ErrorCodes.Trash.InvalidState)]
    [TestCase(ContentLifecycleStatus.Trashing, ErrorCodes.Trash.OperationConflict)]
    [TestCase(ContentLifecycleStatus.Restoring, ErrorCodes.Trash.OperationConflict)]
    [TestCase(ContentLifecycleStatus.Purging, ErrorCodes.Common.ResourceNotFound)]
    [TestCase(ContentLifecycleStatus.Purged, ErrorCodes.Common.ResourceNotFound)]
    public async Task ExecuteAsync_ShouldRejectAnUnavailableRoot(ContentLifecycleStatus status, string code)
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var file = StoredFile(status: status);
        harness.Files.Seed(file);

        // Act
        var result = await harness.RequestTrash.ExecuteAsync(new(harness.Context, TrashTestData.Target(file)));

        // Assert
        AssertError(result, code);
        harness.AssertNoWrites();
    }

    [Test]
    public async Task ExecuteAsync_ShouldRejectAnAncestorInAnotherOperation()
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var parent = Snapshot(101, status: ContentLifecycleStatus.Restoring);
        var file = StoredFile(parent: parent);
        harness.SeedFolders(parent);
        harness.Files.Seed(file);

        // Act
        var result = await harness.RequestTrash.ExecuteAsync(new(harness.Context, TrashTestData.Target(file)));

        // Assert
        AssertError(result, ErrorCodes.Trash.OperationConflict);
        harness.AssertNoWrites();
    }

    [Test]
    public async Task ExecuteAsync_ShouldRollBackAndMapAConcurrentVersionChange()
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var file = StoredFile();
        harness.Files.Seed(file);
        harness.UnitOfWork.SaveChangesFailureFactory = _ => CommonError.PreconditionFailed();

        // Act
        var result = await harness.RequestTrash.ExecuteAsync(new(harness.Context, TrashTestData.Target(file)));

        // Assert
        AssertError(result, ErrorCodes.Trash.OperationConflict);
        Assert.That(harness.FileUpdates.Single().ExpectedVersion, Is.EqualTo(file.File.Version));
        Assert.That(harness.WritesAtSave, Is.EqualTo(new[] { (1, 0, 1, 1, 1) }));
        Assert.That(harness.Transaction.CommitCount, Is.Zero);
        Assert.That(harness.Transaction.RollbackCount, Is.EqualTo(1));
    }

    [Test]
    public async Task ExecuteAsync_ShouldRejectUnknownTargetTypeWithoutDependencyCalls()
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var target = new TrashTarget((ContentEntryType)0, Snapshot(101).Folder.PublicId);

        // Act
        var result = await harness.RequestTrash.ExecuteAsync(new(harness.Context, target));

        // Assert
        AssertValidationError(result, ErrorCodes.Trash.TargetTypeInvalid, "Target.Type");
        harness.AssertNoDependencyCalls();
    }

    private static IEnumerable<TestCaseData> TargetsOutsideTheMount()
    {
        yield return new TestCaseData(new TrashTarget(ContentEntryType.File, PublicId(999_801)))
            .SetName("Unknown file");
        yield return new TestCaseData(new TrashTarget(ContentEntryType.File, Snapshot(101).Folder.PublicId))
            .SetName("Folder id sent as a file");
        yield return new TestCaseData(new TrashTarget(ContentEntryType.Folder, StoredFile().File.PublicId))
            .SetName("File id sent as a folder");
        yield return new TestCaseData(TrashTestData.Target(StoredFile(802, mountId: OtherMountId)))
            .SetName("File in another mount");
    }
}
