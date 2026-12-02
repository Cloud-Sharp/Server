using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.Domain.Tags;
using NUnit.Framework;
using ContentFile = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Core.Tests.Domain.Tags;

public sealed class FileTagTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 0, 0, 0, TimeSpan.Zero);

    [TestCase(3L)]
    [TestCase(null)]
    public void Attach_ShouldCreateLinkInFileMount(long? createdByUserId)
    {
        // Arrange
        var file = StoredFile();
        var tag = StoredTag(spaceId: file.SpaceId);

        // Act
        var result = FileTag.Attach(file, tag, createdByUserId, Now);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(result.Value.SpaceId, Is.EqualTo(file.SpaceId));
            Assert.That(result.Value.MountId, Is.EqualTo(file.MountId));
            Assert.That(result.Value.FileId, Is.EqualTo(file.Id));
            Assert.That(result.Value.TagId, Is.EqualTo(tag.Id));
            Assert.That(result.Value.CreatedByUserId, Is.EqualTo(createdByUserId));
            Assert.That(result.Value.CreatedAt, Is.EqualTo(Now));
            Assert.That(result.Value.DeletedAt, Is.Null);
        });
    }

    [Test]
    public void Attach_ShouldReturnSpaceMismatchError()
    {
        // Arrange
        var file = StoredFile();
        var tag = StoredTag(spaceId: 2);

        // Act
        var result = FileTag.Attach(file, tag, 3, Now);

        // Assert
        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors[0].Metadata["ErrorCode"], Is.EqualTo(ErrorCodes.Tag.SpaceMismatch));
    }

    [Test]
    public void Attach_ShouldReturnInvalidStatusError()
    {
        // Arrange
        var file = StoredFile();
        var tag = StoredTag(spaceId: file.SpaceId);
        Assert.That(tag.Delete(Now).IsSuccess, Is.True);

        // Act
        var result = FileTag.Attach(file, tag, 3, Now);

        // Assert
        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors[0].Metadata["ErrorCode"], Is.EqualTo(ErrorCodes.Tag.InvalidStatus));
    }

    [TestCase(0L)]
    [TestCase(-1L)]
    public void Attach_ShouldReturnInvalidReferenceError(long createdByUserId)
    {
        // Arrange
        var file = StoredFile();
        var tag = StoredTag(spaceId: file.SpaceId);

        // Act
        var result = FileTag.Attach(file, tag, createdByUserId, Now);

        // Assert
        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors[0].Metadata["ErrorCode"], Is.EqualTo(ErrorCodes.Content.InvalidReference));
    }

    private static ContentFile StoredFile() => ContentFile.Reconstitute(
        5, Guid.CreateVersion7(Now), 1, 2, null, 3, "notes.txt", "NOTES.TXT", "local", "objects/4", 0,
        null, null, ContentLifecycleStatus.Active, FileScanStatus.Pending, null, null, 1, Now, Now, null, null);

    private static Tag StoredTag(long spaceId) => Tag.Reconstitute(
        6, Guid.CreateVersion7(Now), spaceId, 3, null, "Important", "IMPORTANT", "#FFAA00", TagStatus.Active, 1, Now, Now, null);
}
