using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.UseCases.Folders.Details;
using CloudSharp.Core.UseCases.Folders.Dtos;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using static CloudSharp.Core.Tests.UseCases.Folders.FolderTestData;

namespace CloudSharp.Core.Tests.UseCases.Folders.Details;

[TestFixture]
public sealed class GetFolderUseCaseTests
{
    [TestCase(ContentLifecycleStatus.Active, false)]
    [TestCase(ContentLifecycleStatus.Trashing, true)]
    [TestCase(ContentLifecycleStatus.Trashed, true)]
    public async Task ExecuteAsync_ShouldReturnStoredFolderDetailsAndVersion(ContentLifecycleStatus status, bool hasParent)
    {
        // Arrange
        var mount = ReadContext(SpaceStatus.Archived, MountStatus.Archived);
        var parent = hasParent ? Snapshot(10) : null;
        var stored = Snapshot(11, parent: parent, status: status, version: 19);
        var folder = stored.Folder;
        var reader = new RecordingFolderReader(stored);
        var ancestry = new RecordingFolderAncestryReader();
        if (parent is not null)
        {
            ancestry.SeedChain([parent]);
        }

        // Act
        var result = await UseCase(reader, ancestry).ExecuteAsync(new GetFolderQuery(mount, folder.PublicId));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        var ancestors = result.Value.Folder.Ancestors;
        Assert.That(ancestors, Is.EqualTo(Ancestors(parent is null ? [] : [parent])));
        Assert.That(result.Value, Is.EqualTo(new FolderResultDto(new FolderDto(
            folder.PublicId, mount.Space.SpacePublicId, mount.MountPublicId, stored.ParentFolderPublicId,
            ancestors, folder.Name, status, folder.CreatedAt, folder.UpdatedAt), 19)));
        Assert.That(reader.Reads.Single(), Is.EqualTo((mount.MountId, folder.PublicId)));
    }

    [Test]
    public async Task ExecuteAsync_ShouldReturnAncestorsFromTopLevelToParent()
    {
        // Arrange
        var mount = ReadContext();
        var chain = Chain(3);
        var stored = Snapshot(11, parent: chain[^1]);
        var reader = new RecordingFolderReader(stored);
        var ancestry = new RecordingFolderAncestryReader();
        ancestry.SeedChain(chain);

        // Act
        var result = await UseCase(reader, ancestry).ExecuteAsync(new GetFolderQuery(mount, stored.Folder.PublicId));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value.Folder.Ancestors, Is.EqualTo(Ancestors(chain)));
        Assert.That(ancestry.Reads.Single(), Is.EqualTo((mount.MountId, chain[^1].Folder.Id)));
    }

    [TestCase(ContentLifecycleStatus.Purging)]
    [TestCase(ContentLifecycleStatus.Purged)]
    public async Task ExecuteAsync_ShouldMaskFolderInPurgeLifecycle(ContentLifecycleStatus status)
    {
        // Arrange
        var folder = Snapshot(11, status: status);
        var reader = new RecordingFolderReader(folder);

        // Act
        var result = await UseCase(reader).ExecuteAsync(
            new GetFolderQuery(ReadContext(), folder.Folder.PublicId));

        // Assert
        AssertError(result, ErrorCodes.Common.ResourceNotFound);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ExecuteAsync_ShouldReturnResourceNotFoundForUnresolvedFolder(bool existsInAnotherMount)
    {
        // Arrange
        var mount = ReadContext();
        var otherFolder = Snapshot(11, mountId: mount.MountId + 1);
        var reader = existsInAnotherMount ? new RecordingFolderReader(otherFolder) : new RecordingFolderReader();

        // Act
        var result = await UseCase(reader).ExecuteAsync(new GetFolderQuery(mount, otherFolder.Folder.PublicId));

        // Assert
        AssertError(result, ErrorCodes.Common.ResourceNotFound);
        Assert.That(reader.Reads.Single(), Is.EqualTo((mount.MountId, otherFolder.Folder.PublicId)));
    }

    [Test]
    public async Task ExecuteAsync_ShouldPropagateFolderReaderFailure()
    {
        // Arrange
        var failure = CommonError.DependencyUnavailable();
        var reader = new RecordingFolderReader { Failure = failure };

        // Act
        var result = await UseCase(reader).ExecuteAsync(new GetFolderQuery(ReadContext(), PublicId(11)));

        // Assert
        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors.Single(), Is.SameAs(failure));
    }

    [Test]
    public async Task ExecuteAsync_ShouldPropagateAncestryReaderFailure()
    {
        // Arrange
        var failure = CommonError.DependencyUnavailable();
        var stored = Snapshot(11, parent: Snapshot(10));
        var reader = new RecordingFolderReader(stored);
        var ancestry = new RecordingFolderAncestryReader { Failure = failure };

        // Act
        var result = await UseCase(reader, ancestry).ExecuteAsync(new GetFolderQuery(ReadContext(), stored.Folder.PublicId));

        // Assert
        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors.Single(), Is.SameAs(failure));
    }

    [Test]
    public async Task ExecuteAsync_ShouldReturnDependencyUnavailableWithoutDependencies()
    {
        // Arrange
        var useCase = new GetFolderUseCase();
        var query = new GetFolderQuery(ReadContext(), PublicId(11));

        // Act
        var result = await useCase.ExecuteAsync(query);

        // Assert
        AssertError(result, ErrorCodes.Common.DependencyUnavailable);
    }

    [TestCase(false, ErrorCodes.Content.InvalidReference, nameof(GetFolderQuery.FolderPublicId))]
    [TestCase(true, ErrorCodes.Mount.AuthorizationContextRequired, nameof(GetFolderQuery.Mount))]
    public async Task ExecuteAsync_ShouldReturnValidationErrorWithoutReading(
        bool missingMount, string expectedCode, string property)
    {
        // Arrange
        var query = missingMount ? new GetFolderQuery(null!, PublicId(11)) : new GetFolderQuery(ReadContext(), Guid.Empty);
        var reader = new RecordingFolderReader();
        var ancestry = new RecordingFolderAncestryReader();

        // Act
        var result = await UseCase(reader, ancestry).ExecuteAsync(query);

        // Assert
        AssertValidationError(result, expectedCode, property);
        Assert.That(reader.Reads, Is.Empty);
        Assert.That(ancestry.Reads, Is.Empty);
    }

    private static GetFolderUseCase UseCase(
        RecordingFolderReader reader,
        RecordingFolderAncestryReader? ancestry = null) =>
        new(reader, ancestry ?? new RecordingFolderAncestryReader());
}
