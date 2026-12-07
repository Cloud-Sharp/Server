using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.UseCases.Folders.Dtos;
using CloudSharp.Core.UseCases.Folders.MetadataUpdates;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using static CloudSharp.Core.Tests.UseCases.Folders.FolderTestData;

namespace CloudSharp.Core.Tests.UseCases.Folders.MetadataUpdates;

[TestFixture]
public sealed class UpdateFolderUseCaseTests
{
    [TestCase(" documents ", false, null, "documents")]
    [TestCase(null, true, null, "Documents")]
    [TestCase(" Renamed ", true, 15, "Renamed")]
    public async Task ExecuteAsync_ShouldCommitRequestedChangesWithSingleVersionAdvance(
        string? name, bool includesParent, int? destinationId, string expectedName)
    {
        // Arrange
        var harness = new FolderWriteTestHarness();
        var parent = Snapshot(10, name: "Current parent");
        var target = Snapshot(11, parent: parent, version: 7);
        var destination = destinationId is { } id ? Snapshot(id, name: "Destination") : null;
        harness.SeedFolder(parent);
        harness.SeedFolder(target, parent);
        if (destination is not null)
        {
            harness.SeedFolder(destination);
        }

        var expectedParent = includesParent ? destination : parent;
        var expectedLock = includesParent ? ContentTreeLockMode.Exclusive : ContentTreeLockMode.Shared;
        var mount = harness.Context;
        var command = new UpdateFolderCommand(
            mount, target.Folder.PublicId, target.Folder.Version,
            name is null ? null : new FolderNameChange(name),
            includesParent ? new FolderParentChange(destination?.Folder.PublicId) : null);

        // Act
        var result = await harness.UpdateUseCase.ExecuteAsync(command);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        var (updated, observedVersion) = harness.UpdatedFolders.Single();
        Assert.That(observedVersion, Is.EqualTo(7L));
        Assert.That(updated.Id, Is.EqualTo(target.Folder.Id));
        Assert.That(updated.PublicId, Is.EqualTo(target.Folder.PublicId));
        Assert.That(updated.ParentFolderId, Is.EqualTo(expectedParent?.Folder.Id));
        Assert.That(updated.Name, Is.EqualTo(expectedName));
        Assert.That(updated.Version, Is.EqualTo(8L));
        var ancestors = result.Value.Folder.Ancestors;
        Assert.That(ancestors, Is.EqualTo(Ancestors(expectedParent is null ? [] : [expectedParent])));
        Assert.That(result.Value, Is.EqualTo(new FolderResultDto(new FolderDto(
            target.Folder.PublicId, mount.Space.SpacePublicId, mount.MountPublicId,
            expectedParent?.Folder.PublicId, ancestors, expectedName, ContentLifecycleStatus.Active,
            target.Folder.CreatedAt, Now), 8)));
        Assert.That(harness.Locks.Single(), Is.EqualTo((mount.MountId, expectedLock, 0, 0)));
        Assert.That(harness.ConflictChecks.Single(), Is.EqualTo((
            mount.MountId, expectedParent?.Folder.Id, expectedName.ToUpperInvariant(), (long?)target.Folder.Id)));
        Assert.That(harness.AddedFolders, Is.Empty);
        Assert.That(harness.WritesAtSave, Is.EqualTo(new[] { 1 }));
        Assert.That(harness.TransactionExecutor.CommitCount, Is.EqualTo(1));
        Assert.That(harness.TransactionExecutor.RollbackCount, Is.Zero);
    }

    [TestCase(false, ErrorCodes.Space.Archived)]
    [TestCase(true, ErrorCodes.Mount.Archived)]
    public async Task ExecuteAsync_ShouldRejectArchivedStateBeforeReadingTarget(bool archiveMount, string expectedCode)
    {
        // Arrange
        var harness = new FolderWriteTestHarness(archiveMount ? SpaceStatus.Active : SpaceStatus.Archived);
        if (archiveMount)
        {
            harness.LockedMount = new ContentTreeMountSnapshot(harness.Context.Space.SpaceId, MountStatus.Archived);
        }

        var command = Rename(harness, Snapshot(11));

        // Act
        var result = await harness.UpdateUseCase.ExecuteAsync(command);

        // Assert
        AssertError(result, expectedCode);
        Assert.That(harness.FolderReader.Reads, Is.Empty);
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [TestCase(ContentLifecycleStatus.Purging)]
    [TestCase(ContentLifecycleStatus.Purged)]
    public async Task ExecuteAsync_ShouldMaskPurgingTargetBeforeCheckingVersion(ContentLifecycleStatus status)
    {
        // Arrange
        var harness = new FolderWriteTestHarness();
        var target = Snapshot(11, status: status, version: 7);
        harness.SeedFolder(target);
        var command = Rename(harness, target) with { ExpectedVersion = 6 };

        // Act
        var result = await harness.UpdateUseCase.ExecuteAsync(command);

        // Assert
        AssertError(result, ErrorCodes.Common.ResourceNotFound);
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [Test]
    public async Task ExecuteAsync_ShouldMaskDestinationOutsideMount()
    {
        // Arrange
        var harness = new FolderWriteTestHarness();
        var target = Snapshot(11);
        var destination = Snapshot(15, mountId: harness.Context.MountId + 1);
        harness.SeedFolder(target);
        harness.SeedFolder(destination);
        var command = new UpdateFolderCommand(
            harness.Context, target.Folder.PublicId, target.Folder.Version,
            ParentFolderPublicId: new FolderParentChange(destination.Folder.PublicId));

        // Act
        var result = await harness.UpdateUseCase.ExecuteAsync(command);

        // Assert
        AssertError(result, ErrorCodes.Common.ResourceNotFound);
        Assert.That(harness.FolderReader.Reads, Does.Contain((harness.Context.MountId, destination.Folder.PublicId)));
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [TestCase(ContentLifecycleStatus.Active)]
    [TestCase(ContentLifecycleStatus.Trashing)]
    public async Task ExecuteAsync_ShouldCheckVersionBeforeNoChangeOrLifecycle(ContentLifecycleStatus status)
    {
        // Arrange
        var harness = new FolderWriteTestHarness();
        var target = Snapshot(11, status: status, version: 7);
        harness.SeedFolder(target);
        var command = new UpdateFolderCommand(harness.Context, target.Folder.PublicId, 6,
            new FolderNameChange(target.Folder.Name));

        // Act
        var result = await harness.UpdateUseCase.ExecuteAsync(command);

        // Assert
        AssertError(result, ErrorCodes.Common.PreconditionFailed);
        Assert.That(harness.ConflictChecks, Is.Empty);
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ExecuteAsync_ShouldPreserveVersionAndTimeWithoutSaving(bool includesSameParent)
    {
        // Arrange
        var harness = new FolderWriteTestHarness();
        var parent = Snapshot(10);
        var target = Snapshot(11, parent: parent);
        harness.SeedFolder(parent);
        harness.SeedFolder(target, parent);
        var command = new UpdateFolderCommand(harness.Context, target.Folder.PublicId, target.Folder.Version,
            new FolderNameChange($" {target.Folder.Name} "),
            includesSameParent ? new FolderParentChange(parent.Folder.PublicId) : null);

        // Act
        var result = await harness.UpdateUseCase.ExecuteAsync(command);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value.Version, Is.EqualTo(target.Folder.Version));
        Assert.That(result.Value.Folder.UpdatedAt, Is.EqualTo(target.Folder.UpdatedAt));
        Assert.That(result.Value.Folder.Name, Is.EqualTo(target.Folder.Name));
        Assert.That(result.Value.Folder.ParentFolderPublicId, Is.EqualTo(parent.Folder.PublicId));
        Assert.That(result.Value.Folder.Ancestors, Is.EqualTo(Ancestors([parent])));
        var lockMode = includesSameParent ? ContentTreeLockMode.Exclusive : ContentTreeLockMode.Shared;
        Assert.That(harness.Locks.Single().Mode, Is.EqualTo(lockMode));
        harness.AssertNoWrites();
        Assert.That(harness.TransactionExecutor.RollbackCount, Is.Zero);
    }

    [TestCase(ContentLifecycleStatus.Trashing)]
    [TestCase(ContentLifecycleStatus.Trashed)]
    public async Task ExecuteAsync_ShouldRejectNoChangeOnInactiveTarget(ContentLifecycleStatus status)
    {
        // Arrange
        var harness = new FolderWriteTestHarness();
        var target = Snapshot(11, status: status);
        harness.SeedFolder(target);
        var command = new UpdateFolderCommand(harness.Context, target.Folder.PublicId, target.Folder.Version,
            new FolderNameChange(target.Folder.Name));

        // Act
        var result = await harness.UpdateUseCase.ExecuteAsync(command);

        // Assert
        AssertError(result, ErrorCodes.Folder.InvalidStatus);
        Assert.That(harness.ConflictChecks, Is.Empty);
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ExecuteAsync_ShouldRejectInactiveAncestor(bool belongsToDestination)
    {
        // Arrange
        var harness = new FolderWriteTestHarness();
        var ancestor = Snapshot(10, status: ContentLifecycleStatus.Trashing);
        var target = Snapshot(11, parent: belongsToDestination ? null : ancestor);
        var destination = Snapshot(15, parent: belongsToDestination ? ancestor : null);
        harness.SeedFolder(ancestor);
        if (belongsToDestination)
        {
            harness.SeedFolder(target);
            harness.SeedFolder(destination, ancestor);
        }
        else
        {
            harness.SeedFolder(target, ancestor);
            harness.SeedFolder(destination);
        }

        var command = Rename(harness, target) with { ParentFolderPublicId = new FolderParentChange(destination.Folder.PublicId) };

        // Act
        var result = await harness.UpdateUseCase.ExecuteAsync(command);

        // Assert
        AssertError(result, ErrorCodes.Folder.InvalidStatus);
        Assert.That(harness.ConflictChecks, Is.Empty);
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ExecuteAsync_ShouldRejectCycleBeforeCheckingNames(bool moveBelowDescendant)
    {
        // Arrange
        var harness = new FolderWriteTestHarness();
        var target = Snapshot(11);
        var child = Snapshot(12, parent: target);
        var descendant = Snapshot(13, parent: child);
        harness.SeedFolder(target);
        harness.SeedFolder(child, target);
        harness.SeedFolder(descendant, child, target);
        var destination = moveBelowDescendant ? descendant : target;
        var command = new UpdateFolderCommand(
            harness.Context, target.Folder.PublicId, target.Folder.Version,
            ParentFolderPublicId: new FolderParentChange(destination.Folder.PublicId));

        // Act
        var result = await harness.UpdateUseCase.ExecuteAsync(command);

        // Assert
        AssertError(result, ErrorCodes.Folder.Cycle);
        Assert.That(harness.ConflictChecks, Is.Empty);
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [TestCase(1, 99)]
    [TestCase(97, 3)]
    public async Task ExecuteAsync_ShouldMoveFolderTreeWithinMaximumDepth(int destinationDepth, int subtreeHeight)
    {
        // Arrange
        var harness = new FolderWriteTestHarness { SubtreeHeight = subtreeHeight };
        var target = Snapshot(11);
        var chain = harness.SeedChain(destinationDepth);
        var destination = chain[^1];
        harness.SeedFolder(target);

        // Act
        var result = await harness.UpdateUseCase.ExecuteAsync(MoveTo(harness, target, destination));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(harness.UpdatedFolders.Single().Folder.ParentFolderId, Is.EqualTo(destination.Folder.Id));
        Assert.That(result.Value.Folder.Ancestors, Is.EqualTo(Ancestors(chain)));
        Assert.That(harness.HeightChecks.Single(), Is.EqualTo((
            harness.Context.MountId, target.Folder.Id, 100 - destinationDepth)));
        Assert.That(harness.TransactionExecutor.CommitCount, Is.EqualTo(1));
    }

    [TestCase(1, 100)]
    [TestCase(97, 4)]
    public async Task ExecuteAsync_ShouldRejectMoveBeyondMaximumDepth(int destinationDepth, int subtreeHeight)
    {
        // Arrange
        var harness = new FolderWriteTestHarness { SubtreeHeight = subtreeHeight };
        var target = Snapshot(11);
        var destination = harness.SeedChain(destinationDepth)[^1];
        harness.SeedFolder(target);

        // Act
        var result = await harness.UpdateUseCase.ExecuteAsync(MoveTo(harness, target, destination));

        // Assert
        AssertError(result, ErrorCodes.Folder.DepthExceeded);
        Assert.That(harness.HeightChecks.Single(), Is.EqualTo((
            harness.Context.MountId, target.Folder.Id, 100 - destinationDepth)));
        Assert.That(harness.ConflictChecks, Is.Empty);
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [Test]
    public async Task ExecuteAsync_ShouldRejectMoveBelowFolderAtMaximumDepth()
    {
        // Arrange
        var harness = new FolderWriteTestHarness();
        var target = Snapshot(11);
        var destination = harness.SeedChain(100)[^1];
        harness.SeedFolder(target);

        // Act
        var result = await harness.UpdateUseCase.ExecuteAsync(MoveTo(harness, target, destination));

        // Assert
        AssertError(result, ErrorCodes.Folder.DepthExceeded);
        Assert.That(harness.HeightChecks, Is.Empty);
        Assert.That(harness.ConflictChecks, Is.Empty);
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [Test]
    public async Task ExecuteAsync_ShouldPropagateSubtreeHeightReadFailureAndRollback()
    {
        // Arrange
        var failure = CommonError.DependencyUnavailable();
        var harness = new FolderWriteTestHarness { HeightReadFailure = failure };
        var target = Snapshot(11);
        var destination = Snapshot(15, name: "Destination");
        harness.SeedFolder(target);
        harness.SeedFolder(destination);

        // Act
        var result = await harness.UpdateUseCase.ExecuteAsync(MoveTo(harness, target, destination));

        // Assert
        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors.Single(), Is.SameAs(failure));
        Assert.That(harness.ConflictChecks, Is.Empty);
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [Test]
    public async Task ExecuteAsync_ShouldRejectOccupiedNameAtNewLocation()
    {
        // Arrange
        var harness = new FolderWriteTestHarness { HasNameConflict = true };
        var target = Snapshot(11);
        var destination = Snapshot(15, name: "Destination");
        harness.SeedFolder(target);
        harness.SeedFolder(destination);
        var command = new UpdateFolderCommand(
            harness.Context, target.Folder.PublicId, target.Folder.Version,
            ParentFolderPublicId: new FolderParentChange(destination.Folder.PublicId));

        // Act
        var result = await harness.UpdateUseCase.ExecuteAsync(command);

        // Assert
        AssertError(result, ErrorCodes.Folder.NameConflict);
        Assert.That(harness.ConflictChecks.Single(), Is.EqualTo((
            harness.Context.MountId, (long?)destination.Folder.Id, target.Folder.NormalizedName, (long?)target.Folder.Id)));
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [TestCase(ErrorCodes.Common.PreconditionFailed, ErrorCodes.Common.PreconditionFailed)]
    [TestCase(ErrorCodes.Content.NameConflict, ErrorCodes.Folder.NameConflict)]
    public async Task ExecuteAsync_ShouldReturnSaveFailureAndRollback(string saveCode, string expectedCode)
    {
        // Arrange
        var harness = new FolderWriteTestHarness();
        var target = Snapshot(11, version: 7);
        harness.SeedFolder(target);
        harness.UnitOfWork.SaveChangesFailureFactory = _ => ReadError(saveCode);

        // Act
        var result = await harness.UpdateUseCase.ExecuteAsync(Rename(harness, target));

        // Assert
        AssertError(result, expectedCode);
        Assert.That(harness.UpdatedFolders.Single().ExpectedVersion, Is.EqualTo(7L));
        Assert.That(harness.WritesAtSave, Is.EqualTo(new[] { 1 }));
        harness.AssertRolledBack();
    }

    [Test]
    public async Task ExecuteAsync_ShouldTranslateInvalidDomainStateAndRollback()
    {
        // Arrange
        var harness = new FolderWriteTestHarness();
        var target = Snapshot(11);
        harness.SeedFolder(target);
        harness.Clock.SetUtcNow(target.Folder.UpdatedAt.AddSeconds(-1));

        // Act
        var result = await harness.UpdateUseCase.ExecuteAsync(Rename(harness, target));

        // Assert
        AssertError(result, ErrorCodes.Common.RequestConflict);
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [Test]
    public async Task ExecuteAsync_ShouldReturnDependencyUnavailableWithoutDependencies()
    {
        // Arrange
        var useCase = new UpdateFolderUseCase();
        var command = new UpdateFolderCommand(WriteContext(), PublicId(11), 7, new FolderNameChange("Renamed"));

        // Act
        var result = await useCase.ExecuteAsync(command);

        // Assert
        AssertError(result, ErrorCodes.Common.DependencyUnavailable);
    }

    [TestCaseSource(nameof(InvalidCommands))]
    public async Task ExecuteAsync_ShouldReturnValidationErrorBeforeTransaction(
        UpdateFolderCommand command, string expectedCode, string property)
    {
        // Arrange
        var harness = new FolderWriteTestHarness();

        // Act
        var result = await harness.UpdateUseCase.ExecuteAsync(command);

        // Assert
        AssertValidationError(result, expectedCode, property);
        harness.AssertNoDependenciesCalled();
    }

    private static IEnumerable<TestCaseData> InvalidCommands()
    {
        var command = new UpdateFolderCommand(WriteContext(), PublicId(11), 7, new FolderNameChange("Renamed"));
        yield return new TestCaseData(command with { Mount = null! }, ErrorCodes.Mount.AuthorizationContextRequired,
            nameof(command.Mount)).SetName("{m}(missing Mount context)");
        yield return new TestCaseData(command with { FolderPublicId = Guid.Empty }, ErrorCodes.Content.InvalidReference,
            nameof(command.FolderPublicId)).SetName("{m}(invalid folder PublicId)");
        yield return new TestCaseData(command with { ExpectedVersion = 0 }, ErrorCodes.Folder.ExpectedVersionInvalid,
            nameof(command.ExpectedVersion)).SetName("{m}(zero expected version)");
        yield return new TestCaseData(command with { Name = null }, ErrorCodes.Folder.ChangesRequired,
            string.Empty).SetName("{m}(empty patch)");
        yield return new TestCaseData(command with { Name = new FolderNameChange(null) }, ErrorCodes.Content.NameInvalid,
            nameof(command.Name)).SetName("{m}(explicitly null name)");
        yield return new TestCaseData(command with { Name = new FolderNameChange("name/child") },
            ErrorCodes.Content.NameInvalid, nameof(command.Name)).SetName("{m}(reserved name character)");
        yield return new TestCaseData(command with { ParentFolderPublicId = new FolderParentChange(Guid.Empty) },
            ErrorCodes.Content.InvalidReference, nameof(command.ParentFolderPublicId)).SetName("{m}(invalid destination PublicId)");
    }

    private static UpdateFolderCommand Rename(FolderWriteTestHarness harness, FolderReadSnapshot target) =>
        new(harness.Context, target.Folder.PublicId, target.Folder.Version, new FolderNameChange("Renamed"));

    private static UpdateFolderCommand MoveTo(
        FolderWriteTestHarness harness,
        FolderReadSnapshot target,
        FolderReadSnapshot destination) =>
        new(harness.Context, target.Folder.PublicId, target.Folder.Version,
            ParentFolderPublicId: new FolderParentChange(destination.Folder.PublicId));
}
