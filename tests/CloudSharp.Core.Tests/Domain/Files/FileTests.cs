using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Files;
using NUnit.Framework;
using ContentFile = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Core.Tests.Domain.Files;

public sealed class FileTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 0, 0, 0, TimeSpan.Zero);

    [TestCase(FileScanStatus.Pending)]
    [TestCase(FileScanStatus.Failed)]
    [TestCase(FileScanStatus.Passed)]
    public void CanDownload_ShouldAllowAvailableActiveFile(FileScanStatus scanStatus)
    {
        var file = ContentFile.Reconstitute(
            7, Guid.CreateVersion7(Now), 1, 2, null, 3, "notes.txt", "NOTES.TXT", "local", "objects/4", 0,
            null, null, ContentLifecycleStatus.Active, scanStatus, FileAccessStatus.Available, null, 1, Now, Now, null, null);

        var result = file.CanDownload();

        Assert.That(result.IsSuccess, Is.True);
    }

    [Test]
    public void Quarantine_ShouldBlockAccessAcrossTrashAndRestore()
    {
        var file = ContentFile.Create(1, 2, 3, 4, "notes.txt", "local", "objects/4", 0, Now).Value;

        var quarantined = file.Quarantine(Now.AddMinutes(1));
        Assert.That(file.BeginTrash(5, Now.AddMinutes(2)).IsSuccess, Is.True);
        Assert.That(file.MarkTrashed(Now.AddMinutes(3)).IsSuccess, Is.True);
        Assert.That(file.Restore(null, "archived.txt", Now.AddMinutes(4)).IsSuccess, Is.True);

        Assert.That(quarantined.IsSuccess, Is.True);
        Assert.That(file.ScanStatus, Is.EqualTo(FileScanStatus.Malicious));
        Assert.That(file.AccessStatus, Is.EqualTo(FileAccessStatus.Quarantined));
        Assert.That(file.StorageObjectKey, Is.EqualTo("objects/4"));
        Assert.That(file.CanDownload().Errors.Select(error => error.Metadata["ErrorCode"]), Does.Contain(ErrorCodes.File.Quarantined));
        Assert.That(file.CanShare().IsFailed, Is.True);
        Assert.That(file.CanPreview().IsFailed, Is.True);
    }

    [Test]
    public void MarkPurged_ShouldPreventAccessAndFurtherChanges()
    {
        var file = ContentFile.Create(1, 2, null, 3, "notes.txt", "local", "objects/4", 0, Now).Value;
        Assert.That(file.BeginTrash(5, Now).IsSuccess, Is.True);
        Assert.That(file.MarkTrashed(Now).IsSuccess, Is.True);
        Assert.That(file.BeginPurge(6, Now).IsSuccess, Is.True);

        var purgedAt = Now.AddMinutes(1);
        var result = file.MarkPurged(purgedAt);

        Assert.That(result.IsSuccess, Is.True);
        Assert.That(file.LifecycleStatus, Is.EqualTo(ContentLifecycleStatus.Purged));
        Assert.That(file.PurgedAt, Is.EqualTo(purgedAt));
        Assert.That(file.TrashOperationId, Is.EqualTo(6));
        Assert.That(file.CanDownload().IsFailed, Is.True);
        Assert.That(file.MarkScanPassed(purgedAt).IsFailed, Is.True);
        Assert.That(file.Restore(null, "notes.txt", purgedAt).IsFailed, Is.True);
        Assert.That(file.Version, Is.EqualTo(5));
    }
}
