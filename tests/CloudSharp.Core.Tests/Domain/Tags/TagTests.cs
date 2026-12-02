using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Tags;
using NUnit.Framework;

namespace CloudSharp.Core.Tests.Domain.Tags;

public sealed class TagTests
{
    private const string ImageKey = "magika:image";
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 0, 0, 0, TimeSpan.Zero);

    [Test]
    public void Create_ShouldNormalizeNameAndPreserveColor()
    {
        var result = Tag.Create(1, 2, "  Important  ", "#ffaA00", Now);

        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value.PublicId.Version, Is.EqualTo(7));
        Assert.That(result.Value.Name, Is.EqualTo("Important"));
        Assert.That(result.Value.NormalizedName, Is.EqualTo("IMPORTANT"));
        Assert.That(result.Value.Color, Is.EqualTo("#ffaA00"));
        Assert.That(result.Value.CreatedByUserId, Is.EqualTo(2));
        Assert.That(result.Value.AutoTagKey, Is.Null);
    }

    [TestCase(0L)]
    [TestCase(-1L)]
    public void Create_ShouldReturnInvalidReferenceError(long createdByUserId)
    {
        // Act
        var result = Tag.Create(1, createdByUserId, "Important", "#FFAA00", Now);

        // Assert
        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors[0].Metadata["ErrorCode"], Is.EqualTo(ErrorCodes.Content.InvalidReference));
    }

    [Test]
    public void CreateForAutoTag_ShouldCreateSystemTag()
    {
        // Act
        var result = Tag.CreateForAutoTag(1, ImageKey, "image", "#4287F5", Now);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(result.Value.CreatedByUserId, Is.Null);
            Assert.That(result.Value.AutoTagKey, Is.EqualTo(ImageKey));
            Assert.That(result.Value.NormalizedName, Is.EqualTo("IMAGE"));
            Assert.That(result.Value.Status, Is.EqualTo(TagStatus.Active));
            Assert.That(result.Value.Version, Is.EqualTo(1));
        });
    }

    [TestCaseSource(nameof(InvalidAutoTagKeys))]
    public void CreateForAutoTag_ShouldReturnAutoTagKeyInvalidError(string? autoTagKey)
    {
        // Act
        var result = Tag.CreateForAutoTag(1, autoTagKey, "image", "#4287F5", Now);

        // Assert
        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors[0].Metadata["ErrorCode"], Is.EqualTo(ErrorCodes.Tag.AutoTagKeyInvalid));
    }

    [Test]
    public void Reconstitute_ShouldRestoreSystemTag()
    {
        // Act
        var tag = Tag.Reconstitute(
            6, Guid.CreateVersion7(Now), 1, null, ImageKey, "image", "IMAGE", "#4287F5", TagStatus.Active, 1, Now, Now, null);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(tag.CreatedByUserId, Is.Null);
            Assert.That(tag.AutoTagKey, Is.EqualTo(ImageKey));
        });
    }

    [TestCase("")]
    [TestCase("image")]
    [TestCase("Magika:image")]
    public void Reconstitute_ShouldThrowArgumentException(string autoTagKey)
    {
        // Act & Assert
        Assert.That(() => StoredTag(spaceId: 1, autoTagKey: autoTagKey), Throws.ArgumentException);
    }

    [TestCase(null)]
    [TestCase("#GGAA00")]
    [TestCase("#FA0")]
    public void ChangeColor_ShouldRejectInvalidHexValue(string? color)
    {
        var tag = Tag.Create(1, 2, "Important", "#FFAA00", Now).Value;

        var result = tag.ChangeColor(color, Now.AddMinutes(1));

        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors[0].Metadata["ErrorCode"], Is.EqualTo(ErrorCodes.Tag.InvalidColor));
        Assert.That(tag.Color, Is.EqualTo("#FFAA00"));
        Assert.That(tag.Version, Is.EqualTo(1));
    }

    [Test]
    public void UpdateNameAndColor_ShouldAdvanceVersionOnce()
    {
        // Arrange
        var tag = StoredTag(spaceId: 1);
        var updatedAt = Now.AddMinutes(1);

        // Act
        var result = tag.UpdateNameAndColor("  Urgent  ", "#000000", updatedAt);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(tag.Name, Is.EqualTo("Urgent"));
            Assert.That(tag.NormalizedName, Is.EqualTo("URGENT"));
            Assert.That(tag.Color, Is.EqualTo("#000000"));
            Assert.That(tag.Version, Is.EqualTo(2));
            Assert.That(tag.UpdatedAt, Is.EqualTo(updatedAt));
        });
    }

    [TestCase(null, "#000000", "Important", "#000000")]
    [TestCase("Urgent", null, "Urgent", "#FFAA00")]
    public void UpdateNameAndColor_ShouldKeepOmittedValue(
        string? name, string? color, string expectedName, string expectedColor)
    {
        // Arrange
        var tag = StoredTag(spaceId: 1);

        // Act
        var result = tag.UpdateNameAndColor(name, color, Now.AddMinutes(1));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(tag.Name, Is.EqualTo(expectedName));
            Assert.That(tag.Color, Is.EqualTo(expectedColor));
            Assert.That(tag.Version, Is.EqualTo(2));
        });
    }

    [TestCase(null, null)]
    [TestCase("Important", "#FFAA00")]
    public void UpdateNameAndColor_ShouldKeepVersion(string? name, string? color)
    {
        // Arrange
        var tag = StoredTag(spaceId: 1);

        // Act
        var result = tag.UpdateNameAndColor(name, color, Now.AddMinutes(1));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(tag.Version, Is.EqualTo(1));
        Assert.That(tag.UpdatedAt, Is.EqualTo(Now));
    }

    [TestCase(" ", "#000000", ErrorCodes.Tag.NameInvalid)]
    [TestCase("Urgent", "#FA0", ErrorCodes.Tag.InvalidColor)]
    public void UpdateNameAndColor_ShouldReturnValidationError(string? name, string? color, string expectedCode)
    {
        // Arrange
        var tag = StoredTag(spaceId: 1);

        // Act
        var result = tag.UpdateNameAndColor(name, color, Now.AddMinutes(1));

        // Assert
        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors[0].Metadata["ErrorCode"], Is.EqualTo(expectedCode));
        Assert.Multiple(() =>
        {
            Assert.That(tag.Name, Is.EqualTo("Important"));
            Assert.That(tag.Color, Is.EqualTo("#FFAA00"));
            Assert.That(tag.Version, Is.EqualTo(1));
        });
    }

    [TestCase(null)]
    [TestCase(ImageKey)]
    public void AssignAutoTagKey_ShouldSetKeyWithoutAdvancingVersion(string? currentKey)
    {
        // Arrange
        var tag = StoredTag(spaceId: 1, autoTagKey: currentKey);

        // Act
        var result = tag.AssignAutoTagKey(ImageKey);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(tag.AutoTagKey, Is.EqualTo(ImageKey));
            Assert.That(tag.Version, Is.EqualTo(1));
            Assert.That(tag.UpdatedAt, Is.EqualTo(Now));
        });
    }

    [TestCaseSource(nameof(InvalidAutoTagKeys))]
    public void AssignAutoTagKey_ShouldReturnAutoTagKeyInvalidError(string? autoTagKey)
    {
        // Arrange
        var tag = StoredTag(spaceId: 1);

        // Act
        var result = tag.AssignAutoTagKey(autoTagKey);

        // Assert
        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors[0].Metadata["ErrorCode"], Is.EqualTo(ErrorCodes.Tag.AutoTagKeyInvalid));
        Assert.That(tag.AutoTagKey, Is.Null);
    }

    [Test]
    public void AssignAutoTagKey_ShouldReturnInvalidStateError()
    {
        // Arrange
        var tag = StoredTag(spaceId: 1, autoTagKey: "magika:video");

        // Act
        var result = tag.AssignAutoTagKey(ImageKey);

        // Assert
        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors[0].Metadata["ErrorCode"], Is.EqualTo(ErrorCodes.Content.InvalidState));
        Assert.That(tag.AutoTagKey, Is.EqualTo("magika:video"));
    }

    [Test]
    public void AssignAutoTagKey_ShouldReturnInvalidStatusError()
    {
        // Arrange
        var tag = StoredTag(spaceId: 1, TagStatus.Deleted);

        // Act
        var result = tag.AssignAutoTagKey(ImageKey);

        // Assert
        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors[0].Metadata["ErrorCode"], Is.EqualTo(ErrorCodes.Tag.InvalidStatus));
        Assert.That(tag.AutoTagKey, Is.Null);
    }

    [Test]
    public void Delete_ShouldKeepAutoTagKey()
    {
        // Arrange
        var tag = StoredTag(spaceId: 1, autoTagKey: ImageKey);
        var deletedAt = Now.AddMinutes(1);

        // Act
        var result = tag.Delete(deletedAt);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(tag.Status, Is.EqualTo(TagStatus.Deleted));
            Assert.That(tag.DeletedAt, Is.EqualTo(deletedAt));
            Assert.That(tag.AutoTagKey, Is.EqualTo(ImageKey));
        });
    }

    [Test]
    public void MergeInto_ShouldDeleteSourceTag()
    {
        // Arrange
        var source = StoredTag(spaceId: 1);
        var target = StoredTag(spaceId: 1);
        var mergedAt = Now.AddMinutes(1);

        // Act
        var result = source.MergeInto(target, mergedAt);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(source.Status, Is.EqualTo(TagStatus.Deleted));
            Assert.That(source.DeletedAt, Is.EqualTo(mergedAt));
            Assert.That(source.Version, Is.EqualTo(2));
            Assert.That(target.Status, Is.EqualTo(TagStatus.Active));
            Assert.That(target.Version, Is.EqualTo(1));
        });
    }

    [Test]
    public void MergeInto_ShouldMoveAutoTagKeyToTarget()
    {
        // Arrange
        var source = StoredTag(spaceId: 1, autoTagKey: ImageKey);
        var target = StoredTag(spaceId: 1);

        // Act
        var result = source.MergeInto(target, Now.AddMinutes(1));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(source.AutoTagKey, Is.Null);
            Assert.That(target.AutoTagKey, Is.EqualTo(ImageKey));
            Assert.That(target.Version, Is.EqualTo(1));
            Assert.That(target.UpdatedAt, Is.EqualTo(Now));
        });
    }

    [Test]
    public void MergeInto_ShouldKeepAutoTagKeyOnSource()
    {
        // Arrange
        var source = StoredTag(spaceId: 1, autoTagKey: ImageKey);
        var target = StoredTag(spaceId: 1, autoTagKey: "magika:video");

        // Act
        var result = source.MergeInto(target, Now.AddMinutes(1));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(source.Status, Is.EqualTo(TagStatus.Deleted));
            Assert.That(source.AutoTagKey, Is.EqualTo(ImageKey));
            Assert.That(target.AutoTagKey, Is.EqualTo("magika:video"));
        });
    }

    [TestCaseSource(nameof(InvalidMerges))]
    public void MergeInto_ShouldReturnError(
        TagStatus sourceStatus, bool mergeIntoItself, long targetSpaceId, TagStatus targetStatus, string expectedCode)
    {
        // Arrange
        var source = StoredTag(spaceId: 1, sourceStatus, ImageKey);
        var target = mergeIntoItself ? source : StoredTag(targetSpaceId, targetStatus);

        // Act
        var result = source.MergeInto(target, Now.AddMinutes(1));

        // Assert
        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors[0].Metadata["ErrorCode"], Is.EqualTo(expectedCode));
        Assert.Multiple(() =>
        {
            Assert.That(source.Status, Is.EqualTo(sourceStatus));
            Assert.That(source.Version, Is.EqualTo(1));
            Assert.That(source.AutoTagKey, Is.EqualTo(ImageKey));
        });
    }

    [Test]
    public void MergeInto_ShouldReturnInvalidStateError()
    {
        // Arrange
        var source = StoredTag(spaceId: 1, autoTagKey: ImageKey);
        var target = StoredTag(spaceId: 1);

        // Act
        var result = source.MergeInto(target, Now.AddMinutes(-1));

        // Assert
        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors[0].Metadata["ErrorCode"], Is.EqualTo(ErrorCodes.Content.InvalidState));
        Assert.Multiple(() =>
        {
            Assert.That(source.Status, Is.EqualTo(TagStatus.Active));
            Assert.That(source.AutoTagKey, Is.EqualTo(ImageKey));
            Assert.That(target.AutoTagKey, Is.Null);
        });
    }

    private static IEnumerable<TestCaseData> InvalidAutoTagKeys()
    {
        yield return new TestCaseData((string?)null).SetName("{m}(missing key)");
        yield return new TestCaseData("image").SetName("{m}(no source)");
        yield return new TestCaseData("magika:").SetName("{m}(no value)");
        yield return new TestCaseData("Magika:image").SetName("{m}(uppercase)");
        yield return new TestCaseData("magika:image:png").SetName("{m}(two separators)");
        yield return new TestCaseData("magika:" + new string('a', 58)).SetName("{m}(longer than 64 characters)");
    }

    private static IEnumerable<TestCaseData> InvalidMerges()
    {
        yield return new TestCaseData(TagStatus.Active, true, 1L, TagStatus.Active, ErrorCodes.Content.InvalidReference)
            .SetName("{m}(merge into itself)");
        yield return new TestCaseData(TagStatus.Active, false, 2L, TagStatus.Active, ErrorCodes.Tag.SpaceMismatch)
            .SetName("{m}(target in another space)");
        yield return new TestCaseData(TagStatus.Active, false, 1L, TagStatus.Deleted, ErrorCodes.Tag.InvalidStatus)
            .SetName("{m}(deleted target)");
        yield return new TestCaseData(TagStatus.Deleted, false, 1L, TagStatus.Active, ErrorCodes.Tag.InvalidStatus)
            .SetName("{m}(deleted source)");
    }

    private static Tag StoredTag(long spaceId, TagStatus status = TagStatus.Active, string? autoTagKey = null) =>
        Tag.Reconstitute(
            6, Guid.CreateVersion7(Now), spaceId, 3, autoTagKey, "Important", "IMPORTANT", "#FFAA00", status, 1, Now, Now,
            status == TagStatus.Deleted ? Now : null);
}
