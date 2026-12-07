using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.TrashOperations;
using NUnit.Framework;
using static CloudSharp.Core.Tests.UseCases.Files.FileTestData;
using static CloudSharp.Core.Tests.UseCases.Folders.FolderTestData;

namespace CloudSharp.Core.Tests.UseCases.Trash.PurgeRequests;

[TestFixture]
public class RequestPurgeUseCaseTests
{
    [Test]
    public async Task ExecuteAsync_ShouldQueuePurgeForAFileInsideATrashedFolder()
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var parent = Snapshot(101, status: ContentLifecycleStatus.Trashed);
        var file = StoredFile(parent: parent, status: ContentLifecycleStatus.Trashed);
        harness.SeedFolders(parent);
        harness.Files.Seed(file);

        // Act
        var result = await harness.RequestPurge.ExecuteAsync(new(harness.Context, TrashTestData.Target(file)));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        var operation = harness.Operations.Adds.Single();
        Assert.That(result.Value.OperationPublicId, Is.EqualTo(operation.PublicId));
        Assert.That(result.Value.OperationType, Is.EqualTo(TrashOperationType.Purge));
        Assert.That(result.Value.Status, Is.EqualTo(TrashOperationStatus.Pending));
        Assert.That(result.Value.ProcessedCount, Is.Zero);
        Assert.That(operation.RequestedByUserId, Is.EqualTo(harness.Context.Space.UserId));
        Assert.That(harness.Locks, Is.EqualTo(new[] { (MountId, ContentTreeLockMode.Shared, 0) }));
        var update = harness.FileUpdates.Single();
        Assert.That(update.Entry.Id, Is.EqualTo(file.File.Id));
        Assert.That(update.Entry.LifecycleStatus, Is.EqualTo(ContentLifecycleStatus.Purging));
        Assert.That(update.Entry.TrashOperationId, Is.EqualTo(TrashTestData.NewOperationId));
        Assert.That(update.Entry.TrashedAt, Is.EqualTo(file.File.TrashedAt));
        Assert.That(update.Entry.PurgedAt, Is.Null);
        Assert.That(update.ExpectedVersion, Is.EqualTo(file.File.Version));
        Assert.That(harness.Effects.Events,
            Is.EqualTo(new[] { (TrashOperationEventKind.TrashOperationRequested, operation.PublicId) }));
        Assert.That(harness.Effects.Audits,
            Is.EqualTo(new[] { (operation.PublicId, (long?)harness.Context.Space.UserId, (string?)null) }));
        Assert.That(harness.WritesAtSave, Is.EqualTo(new[] { (1, 0, 1, 1, 1) }));
        Assert.That(harness.Transaction.CommitCount, Is.EqualTo(1));
    }

    [Test]
    public async Task ExecuteAsync_ShouldQueuePurgeForAFolderUnderAnExclusiveLock()
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var root = Snapshot(101, status: ContentLifecycleStatus.Trashed);
        var child = StoredFile(parent: root, status: ContentLifecycleStatus.Purging);
        harness.SeedFolders(root);
        harness.Files.Seed(child);
        harness.Operations.Seed(TrashTestData.Operation(TrashTestData.Target(child), child.File.Id,
            TrashOperationType.Purge, TrashOperationStatus.Failed));

        // Act
        var result = await harness.RequestPurge.ExecuteAsync(new(harness.Context, TrashTestData.Target(root)));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        var operation = harness.Operations.Adds.Single();
        Assert.That(result.Value.OperationPublicId, Is.EqualTo(operation.PublicId));
        Assert.That(operation.TargetEntryId, Is.EqualTo(root.Folder.Id));
        Assert.That(harness.Locks, Is.EqualTo(new[] { (MountId, ContentTreeLockMode.Exclusive, 0) }));
        var update = harness.FolderUpdates.Single();
        Assert.That(update.Entry.Status, Is.EqualTo(ContentLifecycleStatus.Purging));
        Assert.That(update.Entry.TrashOperationId, Is.EqualTo(TrashTestData.NewOperationId));
        Assert.That(update.Entry.TrashedAt, Is.EqualTo(root.Folder.TrashedAt));
        Assert.That(update.ExpectedVersion, Is.EqualTo(root.Folder.Version));
        Assert.That(harness.FileUpdates, Is.Empty);
        Assert.That(harness.Operations.EarlierChecks, Is.Empty);
        Assert.That(harness.WritesAtSave, Is.EqualTo(new[] { (1, 0, 1, 1, 1) }));
        Assert.That(harness.Transaction.CommitCount, Is.EqualTo(1));
    }

    [Test]
    public async Task ExecuteAsync_ShouldReturnMatchingOperationForPurgingRoot()
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var file = StoredFile(status: ContentLifecycleStatus.Purging);
        harness.Files.Seed(file);
        var operation = TrashTestData.Operation(TrashTestData.Target(file), file.File.Id,
            TrashOperationType.Purge, TrashOperationStatus.Processing);
        harness.Operations.Seed(operation);

        // Act
        var result = await harness.RequestPurge.ExecuteAsync(new(harness.Context, operation.Target));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value.OperationPublicId, Is.EqualTo(operation.PublicId));
        Assert.That(result.Value.Status, Is.EqualTo(operation.Status));
        harness.AssertNoWrites();
    }

    [TestCase(ContentLifecycleStatus.Active, ErrorCodes.Trash.InvalidState)]
    [TestCase(ContentLifecycleStatus.Trashing, ErrorCodes.Trash.OperationConflict)]
    [TestCase(ContentLifecycleStatus.Restoring, ErrorCodes.Trash.OperationConflict)]
    [TestCase(ContentLifecycleStatus.Purged, ErrorCodes.Common.ResourceNotFound)]
    public async Task ExecuteAsync_ShouldRejectAnIneligibleRoot(ContentLifecycleStatus status, string code)
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var file = StoredFile(status: status);
        harness.Files.Seed(file);

        // Act
        var result = await harness.RequestPurge.ExecuteAsync(new(harness.Context, TrashTestData.Target(file)));

        // Assert
        AssertError(result, code);
        harness.AssertNoWrites();
    }

    [Test]
    public async Task ExecuteAsync_ShouldReturnNotFoundForAFileBeingPurgedWithItsFolder()
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var parent = Snapshot(101, status: ContentLifecycleStatus.Purging);
        var file = StoredFile(parent: parent, status: ContentLifecycleStatus.Purging);
        harness.SeedFolders(parent);
        harness.Files.Seed(file);
        harness.Operations.Seed(TrashTestData.Operation(TrashTestData.Target(parent), parent.Folder.Id,
            TrashOperationType.Purge, TrashOperationStatus.Processing));

        // Act
        var result = await harness.RequestPurge.ExecuteAsync(new(harness.Context, TrashTestData.Target(file)));

        // Assert
        AssertError(result, ErrorCodes.Common.ResourceNotFound);
        harness.AssertNoWrites();
    }

    [Test]
    public async Task ExecuteAsync_ShouldRejectInvalidTargetIdWithoutDependencyCalls()
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var target = TrashTestData.Target(StoredFile()) with { PublicId = Guid.Empty };

        // Act
        var result = await harness.RequestPurge.ExecuteAsync(new(harness.Context, target));

        // Assert
        AssertValidationError(result, ErrorCodes.Content.InvalidReference, "Target.PublicId");
        harness.AssertNoDependencyCalls();
    }
}
