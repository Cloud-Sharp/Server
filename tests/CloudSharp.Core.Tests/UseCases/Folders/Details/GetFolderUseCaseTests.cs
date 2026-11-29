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
        var stored = Snapshot(11, parent: hasParent ? Snapshot(10) : null, status: status, version: 19);
        var folder = stored.Folder;
        var reader = new RecordingFolderReader(stored);

        // Act
        var result = await new GetFolderUseCase(reader).ExecuteAsync(new GetFolderQuery(mount, folder.PublicId));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value, Is.EqualTo(new FolderResultDto(new FolderDto(
            folder.PublicId, mount.Space.SpacePublicId, mount.MountPublicId, stored.ParentFolderPublicId,
            folder.Name, status, folder.CreatedAt, folder.UpdatedAt), 19)));
        Assert.That(reader.Reads.Single(), Is.EqualTo((mount.MountId, folder.PublicId)));
    }

    [TestCase(ContentLifecycleStatus.Purging)]
    [TestCase(ContentLifecycleStatus.Purged)]
    public async Task ExecuteAsync_ShouldMaskFolderInPurgeLifecycle(ContentLifecycleStatus status)
    {
        // Arrange
        var folder = Snapshot(11, status: status);
        var reader = new RecordingFolderReader(folder);

        // Act
        var result = await new GetFolderUseCase(reader).ExecuteAsync(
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
        var result = await new GetFolderUseCase(reader).ExecuteAsync(new GetFolderQuery(mount, otherFolder.Folder.PublicId));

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
        var result = await new GetFolderUseCase(reader).ExecuteAsync(new GetFolderQuery(ReadContext(), PublicId(11)));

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

        // Act
        var result = await new GetFolderUseCase(reader).ExecuteAsync(query);

        // Assert
        AssertValidationError(result, expectedCode, property);
        Assert.That(reader.Reads, Is.Empty);
    }
}
