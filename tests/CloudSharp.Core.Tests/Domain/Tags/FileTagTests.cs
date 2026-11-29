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

    [Test]
    public void AttachManual_ShouldRejectTagFromAnotherSpace()
    {
        var file = StoredFile();
        var tag = StoredTag(spaceId: 2);

        var result = FileTag.AttachManual(file, tag, 3, Now);

        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors[0].Metadata["ErrorCode"], Is.EqualTo(ErrorCodes.Tag.SpaceMismatch));
    }

    [Test]
    public void AttachManual_ShouldRejectDeletedTag()
    {
        var file = StoredFile();
        var tag = StoredTag(spaceId: file.SpaceId);
        Assert.That(tag.Delete(Now).IsSuccess, Is.True);

        var result = FileTag.AttachManual(file, tag, 3, Now);

        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors[0].Metadata["ErrorCode"], Is.EqualTo(ErrorCodes.Tag.InvalidStatus));
    }

    [Test]
    public void AttachAuto_ShouldRequireAnalysis()
    {
        var file = StoredFile();
        var tag = StoredTag(spaceId: file.SpaceId);

        var result = FileTag.AttachAuto(file, tag, 0, 0.94m, null, Now);

        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors[0].Metadata["ErrorCode"], Is.EqualTo(ErrorCodes.Tag.AutoAnalysisRequired));
    }

    [Test]
    public void AttachAuto_ShouldPreserveAnalysisAndMount()
    {
        var file = StoredFile();
        var tag = StoredTag(spaceId: file.SpaceId);

        var result = FileTag.AttachAuto(file, tag, 8, 0.94m, null, Now);

        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value.Source, Is.EqualTo(FileTagSource.Auto));
        Assert.That(result.Value.AnalysisId, Is.EqualTo(8));
        Assert.That(result.Value.Confidence, Is.EqualTo(0.94m));
        Assert.That(result.Value.CreatedByUserId, Is.Null);
        Assert.That(result.Value.MountId, Is.EqualTo(file.MountId));
    }

    private static ContentFile StoredFile() => ContentFile.Reconstitute(
        5, Guid.CreateVersion7(Now), 1, 2, null, 3, "notes.txt", "NOTES.TXT", "local", "objects/4", 0,
        null, null, ContentLifecycleStatus.Active, FileScanStatus.Pending, FileAccessStatus.Available, null, 1, Now, Now, null, null);

    private static Tag StoredTag(long spaceId) => Tag.Reconstitute(
        6, Guid.CreateVersion7(Now), spaceId, 3, "Important", "IMPORTANT", "#FFAA00", TagStatus.Active, 1, Now, Now, null);
}
