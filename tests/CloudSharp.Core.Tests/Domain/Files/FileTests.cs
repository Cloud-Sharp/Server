using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Files;
using FluentResults;
using NUnit.Framework;
using ContentFile = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Core.Tests.Domain.Files;

public sealed class FileTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 0, 0, 0, TimeSpan.Zero);
    private static readonly MalwareScanPolicy QuarantinePolicy = new(true, MalwareResponseLevel.Quarantine);

    [TestCase(true, FileScanStatus.Pending)]
    [TestCase(false, FileScanStatus.Skipped)]
    public void Create_ShouldStartScanFromScanSetting(bool malwareScanEnabled, FileScanStatus expectedStatus)
    {
        // Act
        var result = ContentFile.Create(1, 2, 3, 4, "notes.txt", "local", "objects/4", 0, malwareScanEnabled, Now);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(result.Value.ScanStatus, Is.EqualTo(expectedStatus));
            Assert.That(result.Value.MalwareReleasedAt, Is.Null);
            Assert.That(result.Value.Version, Is.EqualTo(1));
        });
    }

    [TestCaseSource(nameof(UnrestrictedFiles))]
    public void GetAccessStatus_ShouldReturnAvailable(FileScanStatus scanStatus, DateTimeOffset? releasedAt, MalwareScanPolicy policy)
    {
        // Arrange
        var file = StoredFile(scanStatus, releasedAt);

        // Act
        var accessStatus = file.GetAccessStatus(policy);

        // Assert
        Assert.That(accessStatus, Is.EqualTo(FileAccessStatus.Available));
    }

    [TestCase(MalwareResponseLevel.Warn, FileAccessStatus.Warning)]
    [TestCase(MalwareResponseLevel.Restrict, FileAccessStatus.Restricted)]
    [TestCase(MalwareResponseLevel.Quarantine, FileAccessStatus.Quarantined)]
    public void GetAccessStatus_ShouldReturnResponseLevelStatus(MalwareResponseLevel level, FileAccessStatus expectedStatus)
    {
        // Arrange
        var file = StoredFile(FileScanStatus.Malicious);

        // Act
        var accessStatus = file.GetAccessStatus(new MalwareScanPolicy(true, level));

        // Assert
        Assert.That(accessStatus, Is.EqualTo(expectedStatus));
    }

    [TestCaseSource(nameof(DownloadableFiles))]
    public void CanDownload_ShouldAllowAccess(FileScanStatus scanStatus, DateTimeOffset? releasedAt, MalwareScanPolicy policy)
    {
        // Arrange
        var file = StoredFile(scanStatus, releasedAt);

        // Act
        var result = file.CanDownload(policy);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
    }

    [Test]
    public void CanDownload_ShouldReturnQuarantinedError()
    {
        // Arrange
        var file = StoredFile(FileScanStatus.Malicious);

        // Act
        var result = file.CanDownload(QuarantinePolicy);

        // Assert
        Assert.That(CodesOf(result), Does.Contain(ErrorCodes.File.Quarantined));
    }

    [Test]
    public void CanDownload_ShouldReturnInvalidStatusError()
    {
        // Arrange
        var file = CreatedFile();
        Assert.That(file.BeginTrash(5, Now.AddMinutes(1)).IsSuccess, Is.True);

        // Act
        var result = file.CanDownload(MalwareScanPolicy.Default);

        // Assert
        Assert.That(CodesOf(result), Does.Contain(ErrorCodes.File.InvalidStatus));
    }

    [TestCase(true, MalwareResponseLevel.Warn)]
    [TestCase(false, MalwareResponseLevel.Quarantine)]
    public void CanPreview_ShouldAllowAccess(bool malwareScanEnabled, MalwareResponseLevel level)
    {
        // Arrange
        var file = StoredFile(FileScanStatus.Malicious);

        // Act
        var result = file.CanPreview(new MalwareScanPolicy(malwareScanEnabled, level));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
    }

    [TestCase(MalwareResponseLevel.Restrict, ErrorCodes.File.MalwareRestricted)]
    [TestCase(MalwareResponseLevel.Quarantine, ErrorCodes.File.Quarantined)]
    public void CanPreview_ShouldReturnMalwareError(MalwareResponseLevel level, string expectedCode)
    {
        // Arrange
        var file = StoredFile(FileScanStatus.Malicious);

        // Act
        var result = file.CanPreview(new MalwareScanPolicy(true, level));

        // Assert
        Assert.That(CodesOf(result), Does.Contain(expectedCode));
    }

    [TestCase(MalwareResponseLevel.Restrict, ErrorCodes.File.MalwareRestricted)]
    [TestCase(MalwareResponseLevel.Quarantine, ErrorCodes.File.Quarantined)]
    public void CanShare_ShouldReturnMalwareError(MalwareResponseLevel level, string expectedCode)
    {
        // Arrange
        var file = StoredFile(FileScanStatus.Malicious);

        // Act
        var result = file.CanShare(new MalwareScanPolicy(true, level));

        // Assert
        Assert.That(CodesOf(result), Does.Contain(expectedCode));
    }

    [Test]
    public void MarkScanPassed_ShouldRecordVerdictAsFileChange()
    {
        // Arrange
        var file = CreatedFile();
        var completedAt = Now.AddMinutes(1);

        // Act
        var result = file.MarkScanPassed(completedAt);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(file.ScanStatus, Is.EqualTo(FileScanStatus.Passed));
            Assert.That(file.Version, Is.EqualTo(2));
            Assert.That(file.UpdatedAt, Is.EqualTo(completedAt));
        });
    }

    [Test]
    public void MarkScanMalicious_ShouldKeepVerdictAcrossTrashAndRestore()
    {
        // Arrange
        var file = CreatedFile();

        // Act
        var result = file.MarkScanMalicious(Now.AddMinutes(1));
        Assert.That(file.BeginTrash(5, Now.AddMinutes(2)).IsSuccess, Is.True);
        Assert.That(file.MarkTrashed(Now.AddMinutes(3)).IsSuccess, Is.True);
        Assert.That(file.Restore(null, "archived.txt", Now.AddMinutes(4)).IsSuccess, Is.True);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(file.ScanStatus, Is.EqualTo(FileScanStatus.Malicious));
            Assert.That(file.MalwareReleasedAt, Is.Null);
            Assert.That(file.StorageObjectKey, Is.EqualTo("objects/4"));
            Assert.That(file.GetAccessStatus(QuarantinePolicy), Is.EqualTo(FileAccessStatus.Quarantined));
            Assert.That(file.GetAccessStatus(MalwareScanPolicy.Default), Is.EqualTo(FileAccessStatus.Available));
        });
    }

    [Test]
    public void SkipScan_ShouldMarkPendingScanSkipped()
    {
        // Arrange
        var file = CreatedFile();
        var skippedAt = Now.AddMinutes(1);

        // Act
        var result = file.SkipScan(skippedAt);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(file.ScanStatus, Is.EqualTo(FileScanStatus.Skipped));
            Assert.That(file.Version, Is.EqualTo(2));
            Assert.That(file.UpdatedAt, Is.EqualTo(skippedAt));
        });
    }

    [Test]
    public void MarkRestored_ShouldClearTrashStateAndKeepFileMetadata()
    {
        // Arrange
        var file = CreatedFile();
        Assert.That(file.MarkScanMalicious(Now.AddMinutes(1)).IsSuccess, Is.True);
        Assert.That(file.BeginTrash(5, Now.AddMinutes(2)).IsSuccess, Is.True);
        Assert.That(file.MarkTrashed(Now.AddMinutes(3)).IsSuccess, Is.True);
        Assert.That(file.BeginRestore(6, name: null, Now.AddMinutes(4)).IsSuccess, Is.True);
        var restoredAt = Now.AddMinutes(5);

        // Act
        var result = file.MarkRestored(restoredAt);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(file.LifecycleStatus, Is.EqualTo(ContentLifecycleStatus.Active));
        Assert.That(file.ParentFolderId, Is.EqualTo(6));
        Assert.That(file.Name, Is.EqualTo("notes.txt"));
        Assert.That(file.StorageObjectKey, Is.EqualTo("objects/4"));
        Assert.That(file.ScanStatus, Is.EqualTo(FileScanStatus.Malicious));
        Assert.That(file.TrashOperationId, Is.Null);
        Assert.That(file.TrashedAt, Is.Null);
        Assert.That(file.Version, Is.EqualTo(6));
        Assert.That(file.UpdatedAt, Is.EqualTo(restoredAt));
    }

    [TestCase(FileScanStatus.Passed)]
    [TestCase(FileScanStatus.Failed)]
    [TestCase(FileScanStatus.Malicious)]
    [TestCase(FileScanStatus.Skipped)]
    public void SkipScan_ShouldReturnInvalidStatusError(FileScanStatus scanStatus)
    {
        // Arrange
        var file = StoredFile(scanStatus);

        // Act
        var result = file.SkipScan(Now.AddDays(2));

        // Assert
        Assert.That(CodesOf(result), Does.Contain(ErrorCodes.File.InvalidStatus));
        Assert.That(file.ScanStatus, Is.EqualTo(scanStatus));
    }

    [Test]
    public void RequestRescan_ShouldReturnFailedScanToPending()
    {
        // Arrange
        var file = CreatedFile();
        Assert.That(file.MarkScanFailed(Now.AddMinutes(1)).IsSuccess, Is.True);
        var requestedAt = Now.AddMinutes(2);

        // Act
        var result = file.RequestRescan(requestedAt);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(file.ScanStatus, Is.EqualTo(FileScanStatus.Pending));
            Assert.That(file.Version, Is.EqualTo(3));
            Assert.That(file.UpdatedAt, Is.EqualTo(requestedAt));
        });
    }

    [TestCaseSource(nameof(NonRescannableFiles))]
    public void RequestRescan_ShouldReturnInvalidStatusError(FileScanStatus scanStatus, ContentLifecycleStatus lifecycleStatus)
    {
        // Arrange
        var file = StoredFile(scanStatus, lifecycleStatus: lifecycleStatus);

        // Act
        var result = file.RequestRescan(Now.AddDays(2));

        // Assert
        Assert.That(CodesOf(result), Does.Contain(ErrorCodes.File.InvalidStatus));
        Assert.That(file.ScanStatus, Is.EqualTo(scanStatus));
    }

    [Test]
    public void ReleaseMalware_ShouldExemptFileFromRestrictions()
    {
        // Arrange
        var file = StoredFile(FileScanStatus.Malicious);
        var releasedAt = Now.AddDays(2);

        // Act
        var result = file.ReleaseMalware(releasedAt);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(file.ScanStatus, Is.EqualTo(FileScanStatus.Malicious));
            Assert.That(file.MalwareReleasedAt, Is.EqualTo(releasedAt));
            Assert.That(file.Version, Is.EqualTo(2));
            Assert.That(file.GetAccessStatus(QuarantinePolicy), Is.EqualTo(FileAccessStatus.Available));
            Assert.That(file.CanDownload(QuarantinePolicy).IsSuccess, Is.True);
        });
    }

    [Test]
    public void ReleaseMalware_ShouldKeepExistingRelease()
    {
        // Arrange
        var releasedAt = Now.AddHours(1);
        var file = StoredFile(FileScanStatus.Malicious, releasedAt);

        // Act
        var result = file.ReleaseMalware(Now.AddDays(2));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(file.MalwareReleasedAt, Is.EqualTo(releasedAt));
            Assert.That(file.Version, Is.EqualTo(1));
        });
    }

    [TestCase(FileScanStatus.Pending)]
    [TestCase(FileScanStatus.Passed)]
    [TestCase(FileScanStatus.Failed)]
    [TestCase(FileScanStatus.Skipped)]
    public void ReleaseMalware_ShouldReturnInvalidStatusError(FileScanStatus scanStatus)
    {
        // Arrange
        var file = StoredFile(scanStatus);

        // Act
        var result = file.ReleaseMalware(Now.AddDays(2));

        // Assert
        Assert.That(CodesOf(result), Does.Contain(ErrorCodes.File.InvalidStatus));
        Assert.That(file.MalwareReleasedAt, Is.Null);
    }

    [TestCaseSource(nameof(InvalidMalwareReleases))]
    public void Reconstitute_ShouldRejectInvalidMalwareRelease(FileScanStatus scanStatus, DateTimeOffset releasedAt)
    {
        // Act & Assert
        Assert.Throws<ArgumentException>(() => StoredFile(scanStatus, releasedAt));
    }

    [Test]
    public void UpdateNameAndParent_ShouldPreserveScanStateAndAdvanceVersionOnce()
    {
        // Arrange
        var checksum = new string('a', 64);
        var file = ContentFile.Create(
            1, 2, 3, 4, "notes.txt", "local", "objects/4", 128, true, Now, "text/plain", checksum).Value;
        Assert.That(file.MarkScanPassed(Now.AddMinutes(1)).IsSuccess, Is.True);
        var observedVersion = file.Version;
        var changedAt = Now.AddMinutes(2);

        // Act
        var result = file.UpdateNameAndParent(" renamed.txt ", 9, changedAt);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(file.Name, Is.EqualTo("renamed.txt"));
            Assert.That(file.ParentFolderId, Is.EqualTo(9));
            Assert.That(file.Version, Is.EqualTo(observedVersion + 1));
            Assert.That(file.UpdatedAt, Is.EqualTo(changedAt));
            Assert.That(file.ScanStatus, Is.EqualTo(FileScanStatus.Passed));
            Assert.That(file.StorageObjectKey, Is.EqualTo("objects/4"));
            Assert.That(file.MimeType, Is.EqualTo("text/plain"));
            Assert.That(file.Sha256Checksum, Is.EqualTo(checksum));
        });
    }

    [TestCase(ContentLifecycleStatus.Active)]
    [TestCase(ContentLifecycleStatus.Trashed)]
    public void MarkTagsChanged_ShouldAdvanceVersion(ContentLifecycleStatus lifecycleStatus)
    {
        // Arrange
        var file = StoredFile(FileScanStatus.Passed, lifecycleStatus: lifecycleStatus);
        var changedAt = Now.AddDays(2);

        // Act
        var result = file.MarkTagsChanged(changedAt);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(file.Version, Is.EqualTo(2));
            Assert.That(file.UpdatedAt, Is.EqualTo(changedAt));
            Assert.That(file.LifecycleStatus, Is.EqualTo(lifecycleStatus));
        });
    }

    [Test]
    public void MarkTagsChanged_ShouldReturnInvalidStatusError()
    {
        // Arrange
        var file = StoredFile(FileScanStatus.Passed, lifecycleStatus: ContentLifecycleStatus.Purging);

        // Act
        var result = file.MarkTagsChanged(Now.AddDays(2));

        // Assert
        Assert.That(CodesOf(result), Does.Contain(ErrorCodes.File.InvalidStatus));
        Assert.That(file.Version, Is.EqualTo(1));
    }

    [Test]
    public void MarkPurged_ShouldPreventAccessAndFurtherChanges()
    {
        var file = ContentFile.Create(1, 2, null, 3, "notes.txt", "local", "objects/4", 0, true, Now).Value;
        Assert.That(file.BeginTrash(5, Now).IsSuccess, Is.True);
        Assert.That(file.MarkTrashed(Now).IsSuccess, Is.True);
        Assert.That(file.BeginPurge(6, Now).IsSuccess, Is.True);

        var purgedAt = Now.AddMinutes(1);
        var result = file.MarkPurged(purgedAt);

        Assert.That(result.IsSuccess, Is.True);
        Assert.That(file.LifecycleStatus, Is.EqualTo(ContentLifecycleStatus.Purged));
        Assert.That(file.PurgedAt, Is.EqualTo(purgedAt));
        Assert.That(file.TrashOperationId, Is.EqualTo(6));
        Assert.That(file.CanDownload(MalwareScanPolicy.Default).IsFailed, Is.True);
        Assert.That(file.MarkScanPassed(purgedAt).IsFailed, Is.True);
        Assert.That(file.SkipScan(purgedAt).IsFailed, Is.True);
        Assert.That(file.Restore(null, "notes.txt", purgedAt).IsFailed, Is.True);
        Assert.That(file.MarkTagsChanged(purgedAt).IsFailed, Is.True);
        Assert.That(file.Version, Is.EqualTo(5));
    }

    private static IEnumerable<TestCaseData> UnrestrictedFiles()
    {
        yield return new TestCaseData(FileScanStatus.Pending, null, QuarantinePolicy).SetName("{m}(pending scan)");
        yield return new TestCaseData(FileScanStatus.Passed, null, QuarantinePolicy).SetName("{m}(passed scan)");
        yield return new TestCaseData(FileScanStatus.Failed, null, QuarantinePolicy).SetName("{m}(technical scan failure)");
        yield return new TestCaseData(FileScanStatus.Skipped, null, QuarantinePolicy).SetName("{m}(skipped scan)");
        yield return new TestCaseData(FileScanStatus.Malicious, (DateTimeOffset?)Now.AddHours(1), QuarantinePolicy)
            .SetName("{m}(released malicious file)");
        yield return new TestCaseData(
                FileScanStatus.Malicious, null, new MalwareScanPolicy(false, MalwareResponseLevel.Quarantine))
            .SetName("{m}(malicious file while scanning is off)");
    }

    private static IEnumerable<TestCaseData> DownloadableFiles()
    {
        foreach (var testCase in UnrestrictedFiles())
        {
            yield return testCase;
        }

        yield return new TestCaseData(
                FileScanStatus.Malicious, null, new MalwareScanPolicy(true, MalwareResponseLevel.Warn))
            .SetName("{m}(malicious file under warn level)");
        yield return new TestCaseData(
                FileScanStatus.Malicious, null, new MalwareScanPolicy(true, MalwareResponseLevel.Restrict))
            .SetName("{m}(malicious file under restrict level)");
    }

    private static IEnumerable<TestCaseData> NonRescannableFiles()
    {
        yield return new TestCaseData(FileScanStatus.Pending, ContentLifecycleStatus.Active).SetName("{m}(pending scan)");
        yield return new TestCaseData(FileScanStatus.Passed, ContentLifecycleStatus.Active).SetName("{m}(passed scan)");
        yield return new TestCaseData(FileScanStatus.Malicious, ContentLifecycleStatus.Active).SetName("{m}(malicious file)");
        yield return new TestCaseData(FileScanStatus.Skipped, ContentLifecycleStatus.Active).SetName("{m}(skipped scan)");
        yield return new TestCaseData(FileScanStatus.Failed, ContentLifecycleStatus.Purging).SetName("{m}(failed scan on purging file)");
    }

    private static IEnumerable<TestCaseData> InvalidMalwareReleases()
    {
        yield return new TestCaseData(FileScanStatus.Passed, Now.AddHours(1)).SetName("{m}(release on non-malicious file)");
        yield return new TestCaseData(FileScanStatus.Malicious, Now.AddTicks(-1)).SetName("{m}(release before creation)");
        yield return new TestCaseData(FileScanStatus.Malicious, Now.AddDays(1).AddTicks(1)).SetName("{m}(release after update)");
        yield return new TestCaseData(FileScanStatus.Malicious, Now.AddHours(1).ToOffset(TimeSpan.FromHours(9)))
            .SetName("{m}(non-UTC release)");
    }

    private static ContentFile CreatedFile() =>
        ContentFile.Create(1, 2, 3, 4, "notes.txt", "local", "objects/4", 0, true, Now).Value;

    private static ContentFile StoredFile(
        FileScanStatus scanStatus,
        DateTimeOffset? releasedAt = null,
        ContentLifecycleStatus lifecycleStatus = ContentLifecycleStatus.Active)
    {
        var wasTrashed = lifecycleStatus is ContentLifecycleStatus.Trashed or ContentLifecycleStatus.Purging;
        return ContentFile.Reconstitute(
            7, Guid.CreateVersion7(Now), 1, 2, null, 3, "notes.txt", "NOTES.TXT", "local", "objects/4", 0,
            null, null, lifecycleStatus, scanStatus, releasedAt, wasTrashed ? 5 : null, 1,
            Now, Now.AddDays(1), wasTrashed ? Now.AddHours(2) : null, null);
    }

    private static IEnumerable<object> CodesOf(IResultBase result) =>
        result.Errors.Select(error => error.Metadata[CloudSharpError.ErrorCodeMetadataKey]);
}
