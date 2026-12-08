using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.UseCases.Folders.Creations;
using CloudSharp.Core.UseCases.Folders.Dtos;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using static CloudSharp.Core.Tests.UseCases.Folders.FolderTestData;

namespace CloudSharp.Core.Tests.UseCases.Folders.Creations;

[TestFixture]
public sealed class CreateFolderUseCaseTests
{
    [TestCase(false)]
    [TestCase(true)]
    public async Task ExecuteAsync_ShouldCreateAndCommitFolderInRequestedLocation(bool hasParent)
    {
        // Arrange
        var harness = new FolderWriteTestHarness();
        var parent = hasParent ? Snapshot(10, name: "Parent") : null;
        if (parent is not null)
        {
            harness.SeedFolder(parent);
        }

        var mount = harness.Context;
        var command = new CreateFolderCommand(mount, parent?.Folder.PublicId, " Documents ");

        // Act
        var result = await harness.CreateUseCase.ExecuteAsync(command);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        var added = harness.AddedFolders.Single();
        Assert.That(added.PublicId.Version, Is.EqualTo(7));
        Assert.That(added.SpaceId, Is.EqualTo(mount.Space.SpaceId));
        Assert.That(added.MountId, Is.EqualTo(mount.MountId));
        Assert.That(added.CreatedByUserId, Is.EqualTo(mount.Space.UserId));
        Assert.That(added.ParentFolderId, Is.EqualTo(parent?.Folder.Id));
        Assert.That(added.NormalizedName, Is.EqualTo("DOCUMENTS"));
        Assert.That(added.Status, Is.EqualTo(ContentLifecycleStatus.Active));
        Assert.That(added.Version, Is.EqualTo(1L));
        var ancestors = result.Value.Folder.Ancestors;
        Assert.That(ancestors, Is.EqualTo(Ancestors(parent is null ? [] : [parent])));
        Assert.That(result.Value, Is.EqualTo(new FolderResultDto(new FolderDto(
            added.PublicId, mount.Space.SpacePublicId, mount.MountPublicId, parent?.Folder.PublicId,
            ancestors, "Documents", ContentLifecycleStatus.Active, Now, Now), 1)));
        Assert.That(harness.Locks.Single(), Is.EqualTo((mount.MountId, ContentTreeLockMode.Shared, 0, 0)));
        Assert.That(harness.SpaceReader.Reads.Single(), Is.EqualTo((mount.Space.SpacePublicId, mount.Space.UserId)));
        Assert.That(harness.ConflictChecks.Single(), Is.EqualTo((mount.MountId, parent?.Folder.Id, "DOCUMENTS", (long?)null)));
        Assert.That(harness.UpdatedFolders, Is.Empty);
        Assert.That(harness.WritesAtSave, Is.EqualTo(new[] { 1 }));
        Assert.That(harness.TransactionExecutor.CommitCount, Is.EqualTo(1));
        Assert.That(harness.TransactionExecutor.RollbackCount, Is.Zero);
    }

    [TestCase(false, ErrorCodes.Space.Archived)]
    [TestCase(true, ErrorCodes.Mount.Archived)]
    public async Task ExecuteAsync_ShouldRejectArchivedStateAfterAuthorization(bool archiveMount, string expectedCode)
    {
        // Arrange
        var harness = new FolderWriteTestHarness(archiveMount ? SpaceStatus.Active : SpaceStatus.Archived);
        if (archiveMount)
        {
            harness.LockedMount = new ContentTreeMountSnapshot(harness.Context.Space.SpaceId, MountStatus.Archived);
        }

        // Act
        var result = await harness.CreateUseCase.ExecuteAsync(new CreateFolderCommand(harness.Context, null, "Documents"));

        // Assert
        AssertError(result, expectedCode);
        Assert.That(harness.ConflictChecks, Is.Empty);
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ExecuteAsync_ShouldRejectMissingOrReplacedLockedMount(bool belongsToAnotherSpace)
    {
        // Arrange
        var harness = new FolderWriteTestHarness();
        harness.LockedMount = belongsToAnotherSpace
            ? new ContentTreeMountSnapshot(harness.Context.Space.SpaceId + 1, MountStatus.Active)
            : null;

        // Act
        var result = await harness.CreateUseCase.ExecuteAsync(new CreateFolderCommand(harness.Context, null, "Documents"));

        // Assert
        AssertError(result, ErrorCodes.Common.ResourceNotFound);
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [TestCase(ContentLifecycleStatus.Active, true)]
    [TestCase(ContentLifecycleStatus.Purging, false)]
    [TestCase(ContentLifecycleStatus.Purged, false)]
    public async Task ExecuteAsync_ShouldMaskUnavailableDestination(ContentLifecycleStatus status, bool otherMount)
    {
        // Arrange
        var harness = new FolderWriteTestHarness();
        var parent = Snapshot(10, status: status, mountId: harness.Context.MountId + (otherMount ? 1 : 0));
        harness.SeedFolder(parent);

        // Act
        var result = await harness.CreateUseCase.ExecuteAsync(
            new CreateFolderCommand(harness.Context, parent.Folder.PublicId, "Documents"));

        // Assert
        AssertError(result, ErrorCodes.Common.ResourceNotFound);
        Assert.That(harness.FolderReader.Reads.Single(), Is.EqualTo((harness.Context.MountId, parent.Folder.PublicId)));
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [TestCase(ContentLifecycleStatus.Trashing, ContentLifecycleStatus.Active)]
    [TestCase(ContentLifecycleStatus.Trashed, ContentLifecycleStatus.Active)]
    [TestCase(ContentLifecycleStatus.Active, ContentLifecycleStatus.Trashing)]
    public async Task ExecuteAsync_ShouldRejectInactiveDestinationChain(
        ContentLifecycleStatus parentStatus, ContentLifecycleStatus ancestorStatus)
    {
        // Arrange
        var harness = new FolderWriteTestHarness();
        var ancestor = Snapshot(9, status: ancestorStatus);
        var parent = Snapshot(10, parent: ancestor, status: parentStatus);
        harness.SeedFolder(parent, ancestor);

        // Act
        var result = await harness.CreateUseCase.ExecuteAsync(
            new CreateFolderCommand(harness.Context, parent.Folder.PublicId, "Documents"));

        // Assert
        AssertError(result, ErrorCodes.Folder.InvalidStatus);
        Assert.That(harness.ConflictChecks, Is.Empty);
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [TestCase(1)]
    [TestCase(99)]
    public async Task ExecuteAsync_ShouldCreateFolderWithinMaximumDepth(int parentDepth)
    {
        // Arrange
        var harness = new FolderWriteTestHarness();
        var chain = harness.SeedChain(parentDepth);
        var parent = chain[^1];

        // Act
        var result = await harness.CreateUseCase.ExecuteAsync(
            new CreateFolderCommand(harness.Context, parent.Folder.PublicId, "Documents"));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(harness.AddedFolders.Single().ParentFolderId, Is.EqualTo(parent.Folder.Id));
        Assert.That(result.Value.Folder.Ancestors, Is.EqualTo(Ancestors(chain)));
        Assert.That(harness.TransactionExecutor.CommitCount, Is.EqualTo(1));
    }

    [Test]
    public async Task ExecuteAsync_ShouldRejectFolderBeyondMaximumDepth()
    {
        // Arrange
        var harness = new FolderWriteTestHarness();
        var parent = harness.SeedChain(100)[^1];

        // Act
        var result = await harness.CreateUseCase.ExecuteAsync(
            new CreateFolderCommand(harness.Context, parent.Folder.PublicId, "Documents"));

        // Assert
        AssertError(result, ErrorCodes.Folder.DepthExceeded);
        Assert.That(harness.ConflictChecks, Is.Empty);
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [Test]
    public async Task ExecuteAsync_ShouldRejectNameAlreadyOccupiedAtDestination()
    {
        // Arrange
        var harness = new FolderWriteTestHarness { HasNameConflict = true };
        var parent = Snapshot(10);
        harness.SeedFolder(parent);

        // Act
        var result = await harness.CreateUseCase.ExecuteAsync(
            new CreateFolderCommand(harness.Context, parent.Folder.PublicId, " documents "));

        // Assert
        AssertError(result, ErrorCodes.Folder.NameConflict);
        Assert.That(harness.ConflictChecks.Single(), Is.EqualTo((
            harness.Context.MountId, (long?)parent.Folder.Id, "DOCUMENTS", (long?)null)));
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [Test]
    public async Task ExecuteAsync_ShouldTranslateSaveNameConflictAndRollback()
    {
        // Arrange
        var harness = new FolderWriteTestHarness();
        harness.UnitOfWork.SaveChangesFailureFactory = _ => ReadError(ErrorCodes.Content.NameConflict);

        // Act
        var result = await harness.CreateUseCase.ExecuteAsync(new CreateFolderCommand(harness.Context, null, "Documents"));

        // Assert
        AssertError(result, ErrorCodes.Folder.NameConflict);
        Assert.That(harness.AddedFolders, Has.Count.EqualTo(1));
        Assert.That(harness.WritesAtSave, Is.EqualTo(new[] { 1 }));
        harness.AssertRolledBack();
    }

    [Test]
    public async Task ExecuteAsync_ShouldPropagateRegistrationFailureAndSkipSave()
    {
        // Arrange
        var failure = CommonError.DependencyUnavailable();
        var harness = new FolderWriteTestHarness { WriterFailure = failure };

        // Act
        var result = await harness.CreateUseCase.ExecuteAsync(new CreateFolderCommand(harness.Context, null, "Documents"));

        // Assert
        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors.Single(), Is.SameAs(failure));
        Assert.That(harness.AddedFolders, Has.Count.EqualTo(1));
        Assert.That(harness.UnitOfWork.SaveChangesCallCount, Is.Zero);
        harness.AssertRolledBack();
    }

    [Test]
    public async Task ExecuteAsync_ShouldReturnDependencyUnavailableWithoutDependencies()
    {
        // Arrange
        var useCase = new CreateFolderUseCase();
        var command = new CreateFolderCommand(WriteContext(), null, "Documents");

        // Act
        var result = await useCase.ExecuteAsync(command);

        // Assert
        AssertError(result, ErrorCodes.Common.DependencyUnavailable);
    }

    [TestCase(null)]
    [TestCase("  ")]
    [TestCase(" . ")]
    [TestCase("..")]
    [TestCase("root/child")]
    [TestCase("name\u0001")]
    public async Task ExecuteAsync_ShouldReturnNameValidationErrorBeforeTransaction(string? name)
    {
        // Arrange
        var harness = new FolderWriteTestHarness();
        var command = new CreateFolderCommand(harness.Context, null, name!);

        // Act
        var result = await harness.CreateUseCase.ExecuteAsync(command);

        // Assert
        AssertValidationError(result, ErrorCodes.Content.NameInvalid, nameof(command.Name));
        harness.AssertNoDependenciesCalled();
    }

    [Test]
    public async Task ExecuteAsync_ShouldRejectNameLongerThan255AfterTrim()
    {
        // Arrange
        var harness = new FolderWriteTestHarness();
        var command = new CreateFolderCommand(harness.Context, null, $" {new string('a', 256)} ");

        // Act
        var result = await harness.CreateUseCase.ExecuteAsync(command);

        // Assert
        AssertValidationError(result, ErrorCodes.Content.NameInvalid, nameof(command.Name));
        harness.AssertNoDependenciesCalled();
    }

    [TestCase(false, ErrorCodes.Content.InvalidReference, nameof(CreateFolderCommand.ParentFolderPublicId))]
    [TestCase(true, ErrorCodes.Mount.AuthorizationContextRequired, nameof(CreateFolderCommand.Mount))]
    public async Task ExecuteAsync_ShouldReturnLocationValidationErrorBeforeTransaction(
        bool missingMount, string expectedCode, string property)
    {
        // Arrange
        var harness = new FolderWriteTestHarness();
        var command = missingMount
            ? new CreateFolderCommand(null!, null, "Documents")
            : new CreateFolderCommand(harness.Context, Guid.Empty, "Documents");

        // Act
        var result = await harness.CreateUseCase.ExecuteAsync(command);

        // Assert
        AssertValidationError(result, expectedCode, property);
        harness.AssertNoDependenciesCalled();
    }
}
