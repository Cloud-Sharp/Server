using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.TrashOperations;
using CloudSharp.Core.UseCases.Trash.RestoreRequests;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using static CloudSharp.Core.Tests.UseCases.Files.FileTestData;
using static CloudSharp.Core.Tests.UseCases.Folders.FolderTestData;

namespace CloudSharp.Core.Tests.UseCases.Trash.RestoreRequests;

[TestFixture]
public class RequestRestoreUseCaseTests
{
    private const long OriginalParentId = 401;
    private const long DestinationParentId = 402;
    private const long PurgedDestinationId = 405;

    [TestCaseSource(nameof(RestoreDestinations))]
    public async Task ExecuteAsync_ShouldReserveDestinationAndKeepOriginalTrashReference(
        RestoreParentChange? change, long? expectedParentId, string? newName)
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var parent = Snapshot(OriginalParentId);
        var destination = Snapshot(DestinationParentId);
        var root = Snapshot(403, parent: parent, status: ContentLifecycleStatus.Trashed);
        harness.SeedFolders(parent, root);
        harness.SeedFolders(destination);
        var command = new RequestRestoreCommand(
            harness.Context, TrashTestData.Target(root), change, newName is null ? null : new RestoreNameChange(newName));

        // Act
        var result = await harness.RequestRestore.ExecuteAsync(command);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value.Status, Is.EqualTo(TrashOperationStatus.Pending));
        Assert.That(result.Value.OperationType, Is.EqualTo(TrashOperationType.Restore));
        Assert.That(result.Value.Target, Is.EqualTo(command.Target));
        Assert.That(result.Value.OperationPublicId, Is.EqualTo(harness.Operations.Adds.Single().PublicId));
        Assert.That(harness.Locks, Is.EqualTo(new[] { (MountId, ContentTreeLockMode.Exclusive, 0) }));

        var update = harness.FolderUpdates.Single();
        Assert.That(update.Entry.Status, Is.EqualTo(ContentLifecycleStatus.Restoring));
        Assert.That(update.Entry.ParentFolderId, Is.EqualTo(expectedParentId));
        Assert.That(update.Entry.Name, Is.EqualTo(newName ?? root.Folder.Name));
        Assert.That(update.Entry.TrashOperationId, Is.EqualTo(root.Folder.TrashOperationId));
        Assert.That(update.Entry.TrashedAt, Is.EqualTo(root.Folder.TrashedAt));
        Assert.That(update.ExpectedVersion, Is.EqualTo(root.Folder.Version));
        Assert.That(harness.Effects.Events,
            Is.EqualTo(new[] { (TrashOperationEventKind.TrashOperationRequested, result.Value.OperationPublicId) }));
        Assert.That(harness.WritesAtSave, Is.EqualTo(new[] { (1, 0, 1, 1, 0) }));
        Assert.That(harness.Transaction.CommitCount, Is.EqualTo(1));
    }

    [Test]
    public async Task ExecuteAsync_ShouldReserveFileDestinationUnderASharedLock()
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var parent = Snapshot(OriginalParentId);
        var file = StoredFile(parent: parent, status: ContentLifecycleStatus.Trashed);
        harness.SeedFolders(parent);
        harness.Files.Seed(file);

        // Act
        var result = await harness.RequestRestore.ExecuteAsync(new(harness.Context, TrashTestData.Target(file)));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value.OperationPublicId, Is.EqualTo(harness.Operations.Adds.Single().PublicId));
        Assert.That(harness.Locks, Is.EqualTo(new[] { (MountId, ContentTreeLockMode.Shared, 0) }));
        Assert.That(harness.HeightChecks, Is.Empty);
        var check = harness.NameChecks.Single();
        Assert.That(check.ParentId, Is.EqualTo(OriginalParentId));
        Assert.That(check.NormalizedName, Is.EqualTo(file.File.NormalizedName));

        var update = harness.FileUpdates.Single();
        Assert.That(update.Entry.LifecycleStatus, Is.EqualTo(ContentLifecycleStatus.Restoring));
        Assert.That(update.Entry.ParentFolderId, Is.EqualTo(OriginalParentId));
        Assert.That(update.Entry.TrashOperationId, Is.EqualTo(file.File.TrashOperationId));
        Assert.That(update.Entry.TrashedAt, Is.EqualTo(file.File.TrashedAt));
        Assert.That(update.ExpectedVersion, Is.EqualTo(file.File.Version));
        Assert.That(harness.FolderUpdates, Is.Empty);
        Assert.That(harness.WritesAtSave, Is.EqualTo(new[] { (1, 0, 1, 1, 0) }));
        Assert.That(harness.Transaction.CommitCount, Is.EqualTo(1));
    }

    [Test]
    public async Task ExecuteAsync_ShouldReturnExistingRestoreWithoutReplacingItsDestination()
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var root = Snapshot(403, status: ContentLifecycleStatus.Restoring);
        harness.SeedFolders(root);
        var operation = TrashTestData.Operation(TrashTestData.Target(root), root.Folder.Id,
            TrashOperationType.Restore, TrashOperationStatus.Processing, id: TrashTestData.NewOperationId);
        harness.Operations.Seed(operation);
        var command = new RequestRestoreCommand(harness.Context, operation.Target,
            new RestoreParentChange(Snapshot(DestinationParentId).Folder.PublicId), new RestoreNameChange("Another name"));

        // Act
        var result = await harness.RequestRestore.ExecuteAsync(command);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value.OperationPublicId, Is.EqualTo(operation.PublicId));
        Assert.That(result.Value.Status, Is.EqualTo(TrashOperationStatus.Processing));
        Assert.That(harness.NameChecks, Is.Empty);
        harness.AssertNoWrites();
    }

    [TestCase(ContentLifecycleStatus.Active, ErrorCodes.Trash.InvalidState)]
    [TestCase(ContentLifecycleStatus.Trashing, ErrorCodes.Trash.OperationConflict)]
    [TestCase(ContentLifecycleStatus.Purging, ErrorCodes.Common.ResourceNotFound)]
    [TestCase(ContentLifecycleStatus.Purged, ErrorCodes.Common.ResourceNotFound)]
    public async Task ExecuteAsync_ShouldRejectAnUnavailableRoot(ContentLifecycleStatus status, string code)
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var root = Snapshot(403, status: status);
        harness.SeedFolders(root);

        // Act
        var result = await harness.RequestRestore.ExecuteAsync(new(harness.Context, TrashTestData.Target(root)));

        // Assert
        AssertError(result, code);
        Assert.That(harness.NameChecks, Is.Empty);
        harness.AssertNoWrites();
    }

    [TestCase(ContentLifecycleStatus.Trashing)]
    [TestCase(ContentLifecycleStatus.Restoring)]
    [TestCase(ContentLifecycleStatus.Purging)]
    public async Task ExecuteAsync_ShouldRejectAnAncestorInAnotherOperation(ContentLifecycleStatus ancestorStatus)
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var parent = Snapshot(OriginalParentId, status: ancestorStatus);
        var root = Snapshot(403, parent: parent, status: ContentLifecycleStatus.Trashed);
        harness.SeedFolders(parent, root);
        var command = new RequestRestoreCommand(
            harness.Context, TrashTestData.Target(root), new RestoreParentChange(null));

        // Act
        var result = await harness.RequestRestore.ExecuteAsync(command);

        // Assert
        AssertError(result, ErrorCodes.Trash.OperationConflict);
        harness.AssertNoWrites();
    }

    [TestCaseSource(nameof(UnavailableDestinations))]
    public async Task ExecuteAsync_ShouldReturnNotFoundForAnUnavailableDestination(Guid destinationPublicId)
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var root = Snapshot(403, status: ContentLifecycleStatus.Trashed);
        harness.SeedFolders(root);
        harness.SeedFolders(Snapshot(DestinationParentId, status: ContentLifecycleStatus.Purging));
        harness.SeedFolders(Snapshot(PurgedDestinationId, status: ContentLifecycleStatus.Purged));
        harness.Files.Seed(StoredFile());
        var command = new RequestRestoreCommand(
            harness.Context, TrashTestData.Target(root), new RestoreParentChange(destinationPublicId));

        // Act
        var result = await harness.RequestRestore.ExecuteAsync(command);

        // Assert
        AssertError(result, ErrorCodes.Common.ResourceNotFound);
        harness.AssertNoWrites();
    }

    [Test]
    public async Task ExecuteAsync_ShouldRejectAnInactiveOriginalParent()
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var parent = Snapshot(OriginalParentId, status: ContentLifecycleStatus.Trashed);
        var root = Snapshot(403, parent: parent, status: ContentLifecycleStatus.Trashed);
        harness.SeedFolders(parent, root);

        // Act
        var result = await harness.RequestRestore.ExecuteAsync(new(harness.Context, TrashTestData.Target(root)));

        // Assert
        AssertError(result, ErrorCodes.Folder.InvalidStatus);
        harness.AssertNoWrites();
    }

    [Test]
    public async Task ExecuteAsync_ShouldRejectDestinationBeyondDepthLimit()
    {
        // Arrange
        var harness = new TrashWriteHarness { SubtreeHeight = 2 };
        var destinationChain = Chain(99);
        var root = Snapshot(403, status: ContentLifecycleStatus.Trashed);
        harness.SeedFolders(destinationChain.ToArray());
        harness.SeedFolders(root);
        var command = new RequestRestoreCommand(harness.Context, TrashTestData.Target(root),
            new RestoreParentChange(destinationChain[^1].Folder.PublicId));

        // Act
        var result = await harness.RequestRestore.ExecuteAsync(command);

        // Assert
        AssertError(result, ErrorCodes.Folder.DepthExceeded);
        Assert.That(harness.HeightChecks, Is.EqualTo(new[] { (MountId, root.Folder.Id, 1) }));
        harness.AssertNoWrites();
    }

    [Test]
    public async Task ExecuteAsync_ShouldRejectOccupiedRestoreNameBeforeStagingChanges()
    {
        // Arrange
        var harness = new TrashWriteHarness { NameConflict = true };
        var root = Snapshot(403, name: "Original", status: ContentLifecycleStatus.Trashed);
        harness.SeedFolders(root);
        var command = new RequestRestoreCommand(
            harness.Context, TrashTestData.Target(root), Name: new RestoreNameChange("Taken"));

        // Act
        var result = await harness.RequestRestore.ExecuteAsync(command);

        // Assert
        AssertError(result, ErrorCodes.Trash.RestoreNameConflict);
        var check = harness.NameChecks.Single();
        Assert.That(check.MountId, Is.EqualTo(MountId));
        Assert.That(check.ParentId, Is.Null);
        Assert.That(check.NormalizedName, Is.EqualTo("TAKEN"));
        harness.AssertNoWrites();
    }

    [Test]
    public async Task ExecuteAsync_ShouldRollBackWhenRestoreNameIsTakenDuringSave()
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var root = Snapshot(403, status: ContentLifecycleStatus.Trashed);
        harness.SeedFolders(root);
        harness.UnitOfWork.SaveChangesFailureFactory = _ =>
            new ContentError(ErrorCodes.Content.NameConflict, "Name was taken during save.");

        // Act
        var result = await harness.RequestRestore.ExecuteAsync(new(harness.Context, TrashTestData.Target(root)));

        // Assert
        AssertError(result, ErrorCodes.Trash.RestoreNameConflict);
        Assert.That(harness.WritesAtSave, Is.EqualTo(new[] { (1, 0, 1, 1, 0) }));
        Assert.That(harness.Transaction.CommitCount, Is.Zero);
        Assert.That(harness.Transaction.RollbackCount, Is.EqualTo(1));
    }

    [TestCase(null)]
    [TestCase("a/b")]
    public async Task ExecuteAsync_ShouldRejectInvalidRestoreNameWithoutDependencyCalls(string? name)
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var command = new RequestRestoreCommand(harness.Context, TrashTestData.Target(Snapshot(403)),
            Name: new RestoreNameChange(name));

        // Act
        var result = await harness.RequestRestore.ExecuteAsync(command);

        // Assert
        AssertValidationError(result, ErrorCodes.Content.NameInvalid, "Restore.Name");
        harness.AssertNoDependencyCalls();
    }

    private static IEnumerable<TestCaseData> RestoreDestinations()
    {
        yield return new TestCaseData(null, OriginalParentId, null)
            .SetName("Omitted destination and name keep the original values");
        yield return new TestCaseData(new RestoreParentChange(null), null, "Renamed folder")
            .SetName("Explicit null moves the root to the mount top level");
        yield return new TestCaseData(
                new RestoreParentChange(Snapshot(DestinationParentId).Folder.PublicId), DestinationParentId, "Renamed folder")
            .SetName("Explicit folder becomes the restore parent");
    }

    private static IEnumerable<TestCaseData> UnavailableDestinations()
    {
        yield return new TestCaseData(PublicId(999_402)).SetName("Unknown destination");
        yield return new TestCaseData(StoredFile().File.PublicId).SetName("File as destination");
        yield return new TestCaseData(Snapshot(DestinationParentId).Folder.PublicId).SetName("Purging destination");
        yield return new TestCaseData(Snapshot(PurgedDestinationId).Folder.PublicId).SetName("Purged destination");
    }
}
