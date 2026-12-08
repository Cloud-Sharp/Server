using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.UseCases.Files.MetadataUpdates;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using static CloudSharp.Core.Tests.UseCases.Files.FileTestData;
using static CloudSharp.Core.Tests.UseCases.Folders.FolderTestData;

namespace CloudSharp.Core.Tests.UseCases.Files.MetadataUpdates;

[TestFixture]
public sealed class UpdateFileUseCaseTests
{
    [TestCaseSource(nameof(FileChanges))]
    public async Task ExecuteAsync_ShouldSaveFileChangesWithOneVersionAdvance(
        FileNameChange? name,
        FileParentChange? parentChange,
        string expectedName,
        FolderReadSnapshot? expectedParent,
        FileScanStatus scanStatus,
        FileAccessStatus expectedAccessStatus)
    {
        // Arrange
        var harness = new FileUpdateTestHarness();
        harness.ScanPolicy.Policy = new MalwareScanPolicy(true, MalwareResponseLevel.Quarantine);
        var parent = Snapshot(21);
        var destination = Snapshot(22);
        var stored = StoredFile(parent: parent, scanStatus: scanStatus);
        var original = stored.File;
        harness.SeedFolder(parent);
        harness.SeedFolder(destination);
        harness.FileReader.Seed(stored);
        var command = new UpdateFileCommand(harness.Context, original.PublicId, original.Version, name, parentChange);

        // Act
        var result = await harness.UseCase.ExecuteAsync(command);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        var changed = result.Value.File;
        Assert.That(result.Value.Version, Is.EqualTo(original.Version + 1));
        Assert.That(changed.FilePublicId, Is.EqualTo(original.PublicId));
        Assert.That(changed.Name, Is.EqualTo(expectedName));
        Assert.That(changed.ParentFolderPublicId, Is.EqualTo(expectedParent?.Folder.PublicId));
        Assert.That(changed.Ancestors, Is.EqualTo(Ancestors(expectedParent is null ? [] : [expectedParent])));
        Assert.That(changed.UpdatedAt, Is.EqualTo(harness.Clock.UtcNow));
        Assert.That(changed.AccessStatus, Is.EqualTo(expectedAccessStatus));
        Assert.That(changed.MimeType, Is.EqualTo(original.MimeType));
        Assert.That(changed.Sha256Checksum, Is.EqualTo(original.Sha256Checksum));

        var update = harness.Updates.Single();
        Assert.That(update.ExpectedVersion, Is.EqualTo(original.Version));
        Assert.That(update.File.Version, Is.EqualTo(result.Value.Version));
        Assert.That(update.File.Name, Is.EqualTo(expectedName));
        Assert.That(update.File.ParentFolderId, Is.EqualTo(expectedParent?.Folder.Id));
        Assert.That(update.File.MimeType, Is.EqualTo(original.MimeType));
        Assert.That(update.File.StorageProvider, Is.EqualTo(original.StorageProvider));
        Assert.That(update.File.StorageObjectKey, Is.EqualTo(original.StorageObjectKey));
        Assert.That(update.File.ScanStatus, Is.EqualTo(original.ScanStatus));
        Assert.That(update.File.MalwareReleasedAt, Is.EqualTo(original.MalwareReleasedAt));

        Assert.That(harness.Locks.Single(), Is.EqualTo((harness.Context.MountId, ContentTreeLockMode.Shared, 0, 0)));
        Assert.That(harness.SpaceReader.Reads.Single(), Is.EqualTo((harness.Context.Space.SpacePublicId, harness.Context.Space.UserId)));
        Assert.That(harness.ConflictChecks.Single(), Is.EqualTo(
            (harness.Context.MountId, expectedParent?.Folder.Id, expectedName.ToUpperInvariant(), (long?)original.Id)));
        Assert.That(harness.UpdatesAtSave, Is.EqualTo(new[] { 1 }));
        Assert.That(harness.UnitOfWork.SaveChangesCallCount, Is.EqualTo(1));
        Assert.That(harness.Annotations.Reads.Single(), Is.EqualTo(new[] { original.Id }));
        Assert.That(harness.TransactionExecutor.CommitCount, Is.EqualTo(1));
        Assert.That(harness.TransactionExecutor.RollbackCount, Is.Zero);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ExecuteAsync_ShouldReturnCurrentFileWithoutWrites(bool includesSameParent)
    {
        // Arrange
        var harness = new FileUpdateTestHarness();
        var parent = Snapshot(21);
        var stored = StoredFile(parent: parent);
        harness.SeedFolder(parent);
        harness.FileReader.Seed(stored);
        var command = new UpdateFileCommand(harness.Context, stored.File.PublicId, stored.File.Version,
            new FileNameChange($" {stored.File.Name} "),
            includesSameParent ? new FileParentChange(parent.Folder.PublicId) : null);

        // Act
        var result = await harness.UseCase.ExecuteAsync(command);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value.Version, Is.EqualTo(stored.File.Version));
        Assert.That(result.Value.File.UpdatedAt, Is.EqualTo(stored.File.UpdatedAt));
        Assert.That(result.Value.File.Name, Is.EqualTo(stored.File.Name));
        Assert.That(result.Value.File.ParentFolderPublicId, Is.EqualTo(stored.ParentFolderPublicId));
        Assert.That(result.Value.File.Ancestors, Is.EqualTo(Ancestors([parent])));
        Assert.That(harness.ConflictChecks, Is.Empty);
        harness.AssertNoWrites();
        Assert.That(harness.TransactionExecutor.RollbackCount, Is.Zero);
    }

    [TestCase(SpaceStatus.Archived, MountStatus.Active, ErrorCodes.Space.Archived)]
    [TestCase(SpaceStatus.Active, MountStatus.Archived, ErrorCodes.Mount.Archived)]
    public async Task ExecuteAsync_ShouldRejectArchivedScope(
        SpaceStatus currentSpaceStatus,
        MountStatus currentMountStatus,
        string expectedCode)
    {
        // Arrange
        var harness = new FileUpdateTestHarness(currentSpaceStatus);
        harness.LockedMount = new ContentTreeMountSnapshot(harness.Context.Space.SpaceId, currentMountStatus);
        var stored = StoredFile();
        harness.FileReader.Seed(stored);

        // Act
        var result = await harness.UseCase.ExecuteAsync(Rename(harness, stored));

        // Assert
        AssertError(result, expectedCode);
        Assert.That(harness.FileReader.Reads, Is.Empty);
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [Test]
    public async Task ExecuteAsync_ShouldMaskMountOutsideAuthorizedSpace()
    {
        // Arrange
        var harness = new FileUpdateTestHarness();
        harness.LockedMount = new ContentTreeMountSnapshot(harness.Context.Space.SpaceId + 1, MountStatus.Active);
        var stored = StoredFile();
        harness.FileReader.Seed(stored);

        // Act
        var result = await harness.UseCase.ExecuteAsync(Rename(harness, stored));

        // Assert
        AssertError(result, ErrorCodes.Common.ResourceNotFound);
        Assert.That(harness.FileReader.Reads, Is.Empty);
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [Test]
    public async Task ExecuteAsync_ShouldMaskFileOutsideAuthorizedMount()
    {
        // Arrange
        var harness = new FileUpdateTestHarness();
        var otherFile = StoredFile(mountId: harness.Context.MountId + 1);
        harness.FileReader.Seed(otherFile);

        // Act
        var result = await harness.UseCase.ExecuteAsync(Rename(harness, otherFile));

        // Assert
        AssertError(result, ErrorCodes.Common.ResourceNotFound);
        Assert.That(harness.FileReader.Reads.Single(), Is.EqualTo((harness.Context.MountId, otherFile.File.PublicId)));
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [TestCase(ContentLifecycleStatus.Purging)]
    [TestCase(ContentLifecycleStatus.Purged)]
    public async Task ExecuteAsync_ShouldMaskFileInPurgeLifecycle(ContentLifecycleStatus status)
    {
        // Arrange
        var harness = new FileUpdateTestHarness();
        var stored = StoredFile(status: status);
        harness.FileReader.Seed(stored);
        var command = Rename(harness, stored) with { ExpectedVersion = stored.File.Version - 1 };

        // Act
        var result = await harness.UseCase.ExecuteAsync(command);

        // Assert
        AssertError(result, ErrorCodes.Common.ResourceNotFound);
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [TestCase(ContentLifecycleStatus.Trashing)]
    [TestCase(ContentLifecycleStatus.Trashed)]
    public async Task ExecuteAsync_ShouldRejectInactiveFile(ContentLifecycleStatus status)
    {
        // Arrange
        var harness = new FileUpdateTestHarness();
        var stored = StoredFile(status: status);
        harness.FileReader.Seed(stored);
        var command = new UpdateFileCommand(harness.Context, stored.File.PublicId, stored.File.Version,
            new FileNameChange(stored.File.Name));

        // Act
        var result = await harness.UseCase.ExecuteAsync(command);

        // Assert
        AssertError(result, ErrorCodes.File.InvalidStatus);
        Assert.That(harness.ConflictChecks, Is.Empty);
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [Test]
    public async Task ExecuteAsync_ShouldRejectInactiveSourceAncestor()
    {
        // Arrange
        var harness = new FileUpdateTestHarness();
        var ancestor = Snapshot(20, status: ContentLifecycleStatus.Trashing);
        var parent = Snapshot(21, parent: ancestor);
        var stored = StoredFile(parent: parent);
        harness.SeedFolder(parent, ancestor);
        harness.FileReader.Seed(stored);

        // Act
        var result = await harness.UseCase.ExecuteAsync(Rename(harness, stored));

        // Assert
        AssertError(result, ErrorCodes.File.InvalidStatus);
        Assert.That(harness.AncestryReads.Single(), Is.EqualTo((harness.Context.MountId, parent.Folder.Id)));
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ExecuteAsync_ShouldRejectInactiveDestination(bool inactiveAncestor)
    {
        // Arrange
        var harness = new FileUpdateTestHarness();
        var ancestor = inactiveAncestor ? Snapshot(20, status: ContentLifecycleStatus.Trashing) : null;
        var destination = Snapshot(22, parent: ancestor,
            status: inactiveAncestor ? ContentLifecycleStatus.Active : ContentLifecycleStatus.Trashing);
        var stored = StoredFile();
        harness.SeedFolder(destination, ancestor is null ? [] : [ancestor]);
        harness.FileReader.Seed(stored);
        var command = Rename(harness, stored) with { ParentFolderPublicId = new FileParentChange(destination.Folder.PublicId) };

        // Act
        var result = await harness.UseCase.ExecuteAsync(command);

        // Assert
        AssertError(result, ErrorCodes.Folder.InvalidStatus);
        Assert.That(harness.ConflictChecks, Is.Empty);
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [TestCaseSource(nameof(UnresolvedDestinations))]
    public async Task ExecuteAsync_ShouldMaskUnresolvedDestination(Guid destinationPublicId, FolderReadSnapshot? folder)
    {
        // Arrange
        var harness = new FileUpdateTestHarness();
        var stored = StoredFile();
        harness.FileReader.Seed(stored);
        if (folder is not null)
        {
            harness.SeedFolder(folder);
        }

        var command = Rename(harness, stored) with { ParentFolderPublicId = new FileParentChange(destinationPublicId) };

        // Act
        var result = await harness.UseCase.ExecuteAsync(command);

        // Assert
        AssertError(result, ErrorCodes.Common.ResourceNotFound);
        Assert.That(harness.FolderReader.Reads.Single(), Is.EqualTo((harness.Context.MountId, destinationPublicId)));
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [TestCase(ContentLifecycleStatus.Active)]
    [TestCase(ContentLifecycleStatus.Trashing)]
    public async Task ExecuteAsync_ShouldRejectStaleVersionBeforeStatusAndChanges(ContentLifecycleStatus status)
    {
        // Arrange
        var harness = new FileUpdateTestHarness();
        var parent = Snapshot(21);
        var stored = StoredFile(parent: parent, status: status);
        harness.SeedFolder(parent);
        harness.FileReader.Seed(stored);
        var command = new UpdateFileCommand(harness.Context, stored.File.PublicId, stored.File.Version - 1,
            new FileNameChange(stored.File.Name));

        // Act
        var result = await harness.UseCase.ExecuteAsync(command);

        // Assert
        AssertError(result, ErrorCodes.Common.PreconditionFailed);
        Assert.That(harness.AncestryReads, Is.Empty);
        Assert.That(harness.ConflictChecks, Is.Empty);
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [Test]
    public async Task ExecuteAsync_ShouldRejectOccupiedNameAtDestination()
    {
        // Arrange
        var harness = new FileUpdateTestHarness { HasNameConflict = true };
        var stored = StoredFile();
        var destination = Snapshot(22);
        harness.FileReader.Seed(stored);
        harness.SeedFolder(destination);
        var command = new UpdateFileCommand(harness.Context, stored.File.PublicId, stored.File.Version,
            ParentFolderPublicId: new FileParentChange(destination.Folder.PublicId));

        // Act
        var result = await harness.UseCase.ExecuteAsync(command);

        // Assert
        AssertError(result, ErrorCodes.File.NameConflict);
        Assert.That(harness.ConflictChecks.Single(), Is.EqualTo((
            harness.Context.MountId, (long?)destination.Folder.Id, stored.File.NormalizedName, (long?)stored.File.Id)));
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [Test]
    public async Task ExecuteAsync_ShouldTranslateInvalidDomainStateAndRollback()
    {
        // Arrange
        var harness = new FileUpdateTestHarness();
        var stored = StoredFile();
        harness.FileReader.Seed(stored);
        harness.Clock.SetUtcNow(stored.File.UpdatedAt.AddSeconds(-1));

        // Act
        var result = await harness.UseCase.ExecuteAsync(Rename(harness, stored));

        // Assert
        AssertError(result, ErrorCodes.Common.RequestConflict);
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [Test]
    public async Task ExecuteAsync_ShouldPropagateWriterFailureAndRollback()
    {
        // Arrange
        var failure = CommonError.DependencyUnavailable();
        var harness = new FileUpdateTestHarness { WriterFailure = failure };
        var stored = StoredFile();
        harness.FileReader.Seed(stored);

        // Act
        var result = await harness.UseCase.ExecuteAsync(Rename(harness, stored));

        // Assert
        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors.Single(), Is.SameAs(failure));
        Assert.That(harness.Updates.Single().ExpectedVersion, Is.EqualTo(stored.File.Version));
        Assert.That(harness.UnitOfWork.SaveChangesCallCount, Is.Zero);
        harness.AssertRolledBack();
    }

    [TestCase(ErrorCodes.Common.PreconditionFailed, ErrorCodes.Common.PreconditionFailed)]
    [TestCase(ErrorCodes.Content.NameConflict, ErrorCodes.File.NameConflict)]
    public async Task ExecuteAsync_ShouldReturnSaveFailureAndRollback(string saveCode, string expectedCode)
    {
        // Arrange
        var harness = new FileUpdateTestHarness();
        var stored = StoredFile();
        harness.FileReader.Seed(stored);
        harness.UnitOfWork.SaveChangesFailureFactory = _ => ReadError(saveCode);

        // Act
        var result = await harness.UseCase.ExecuteAsync(Rename(harness, stored));

        // Assert
        AssertError(result, expectedCode);
        Assert.That(harness.Updates.Single().ExpectedVersion, Is.EqualTo(stored.File.Version));
        Assert.That(harness.UpdatesAtSave, Is.EqualTo(new[] { 1 }));
        Assert.That(harness.UnitOfWork.SaveChangesCallCount, Is.EqualTo(1));
        harness.AssertRolledBack();
    }

    [Test]
    public async Task ExecuteAsync_ShouldPropagateAnnotationFailureAndRollback()
    {
        // Arrange
        var harness = new FileUpdateTestHarness();
        var stored = StoredFile();
        harness.FileReader.Seed(stored);
        var failure = CommonError.DependencyUnavailable();
        harness.Annotations.Failure = failure;

        // Act
        var result = await harness.UseCase.ExecuteAsync(Rename(harness, stored));

        // Assert
        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors.Single(), Is.SameAs(failure));
        harness.AssertRolledBack();
    }

    [TestCaseSource(nameof(InvalidCommands))]
    public async Task ExecuteAsync_ShouldReturnValidationErrorBeforeTransaction(
        UpdateFileCommand command,
        string expectedCode,
        string property)
    {
        // Arrange
        var harness = new FileUpdateTestHarness();

        // Act
        var result = await harness.UseCase.ExecuteAsync(command);

        // Assert
        AssertValidationError(result, expectedCode, property);
        harness.AssertNoDependenciesCalled();
    }

    private static IEnumerable<TestCaseData> FileChanges()
    {
        var parent = Snapshot(21);
        var destination = Snapshot(22);
        yield return new TestCaseData(new FileNameChange("REPORT.pdf"), null, "REPORT.pdf", parent, FileScanStatus.Pending,
                FileAccessStatus.Available)
            .SetName("{m}(case-only rename preserves parent)");
        yield return new TestCaseData(null, new FileParentChange(null), FileName, null, FileScanStatus.Pending,
                FileAccessStatus.Available)
            .SetName("{m}(explicit null parent moves file to root)");
        yield return new TestCaseData(new FileNameChange(" Annual.txt "), new FileParentChange(destination.Folder.PublicId),
                "Annual.txt", destination, FileScanStatus.Malicious, FileAccessStatus.Quarantined)
            .SetName("{m}(rename and move malicious file keeps quarantine)");
    }

    private static IEnumerable<TestCaseData> UnresolvedDestinations()
    {
        var otherMount = Snapshot(22, mountId: MountId + 1);
        yield return new TestCaseData(otherMount.Folder.PublicId, otherMount).SetName("{m}(folder in another Mount)");
        yield return new TestCaseData(StoredFile().File.PublicId, null).SetName("{m}(file PublicId as parent)");

        var purging = Snapshot(22, status: ContentLifecycleStatus.Purging);
        yield return new TestCaseData(purging.Folder.PublicId, purging).SetName("{m}(purging folder)");
    }

    private static IEnumerable<TestCaseData> InvalidCommands()
    {
        var file = StoredFile().File;
        var command = new UpdateFileCommand(WriteContext(), file.PublicId, file.Version, new FileNameChange("Renamed.pdf"));
        yield return new TestCaseData(command with { Mount = null! }, ErrorCodes.Mount.AuthorizationContextRequired,
            nameof(UpdateFileCommand.Mount)).SetName("{m}(missing Mount context)");
        yield return new TestCaseData(command with { FilePublicId = Guid.Empty }, ErrorCodes.Content.InvalidReference,
            nameof(UpdateFileCommand.FilePublicId)).SetName("{m}(invalid file PublicId)");
        yield return new TestCaseData(command with { ExpectedVersion = 0 }, ErrorCodes.File.ExpectedVersionInvalid,
            nameof(UpdateFileCommand.ExpectedVersion)).SetName("{m}(zero expected version)");
        yield return new TestCaseData(command with { Name = null }, ErrorCodes.File.ChangesRequired,
            string.Empty).SetName("{m}(empty patch)");
        yield return new TestCaseData(command with { Name = new FileNameChange(null), ParentFolderPublicId = new FileParentChange(null) },
            ErrorCodes.Content.NameInvalid, nameof(UpdateFileCommand.Name)).SetName("{m}(explicit null name)");
        yield return new TestCaseData(command with { Name = new FileNameChange("name/child") }, ErrorCodes.Content.NameInvalid,
            nameof(UpdateFileCommand.Name)).SetName("{m}(reserved name character)");
        yield return new TestCaseData(command with { ParentFolderPublicId = new FileParentChange(Guid.Empty) },
            ErrorCodes.Content.InvalidReference, nameof(UpdateFileCommand.ParentFolderPublicId))
            .SetName("{m}(invalid destination PublicId)");
    }

    private static UpdateFileCommand Rename(FileUpdateTestHarness harness, FileReadSnapshot stored) =>
        new(harness.Context, stored.File.PublicId, stored.File.Version, new FileNameChange("Renamed.pdf"));
}
