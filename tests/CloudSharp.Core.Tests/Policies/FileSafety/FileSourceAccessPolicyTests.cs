using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.Policies.FileSafety;
using CloudSharp.Core.Tests.UseCases.Files;
using CloudSharp.Core.Tests.UseCases.Folders;
using FluentResults;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using static CloudSharp.Core.Policies.FileSafety.FileAccessPurpose;
using static CloudSharp.Core.Policies.FileSafety.FileSourceAccessPolicy;

namespace CloudSharp.Core.Tests.Policies.FileSafety;

[TestFixture]
internal sealed class FileSourceAccessPolicyTests
{
    private static readonly MalwareScanPolicy Quarantine = new(true, MalwareResponseLevel.Quarantine);

    [TestCase(TestName = "FL-03-03 {m}")]
    public void Evaluate_ShouldHideMissingFile()
    {
        AssertError(Evaluate(null, Download, Quarantine), ErrorCodes.Common.ResourceNotFound);
    }

    [TestCase(SpaceStatus.Deleting, TestName = "FL-03-06 {m}{a}")]
    [TestCase(SpaceStatus.Deleted, TestName = "FL-03-06 {m}{a}")]
    public void Evaluate_ShouldHideFilesInUnavailableSpaces(SpaceStatus status)
    {
        var snapshot = Snapshot() with { SpaceStatus = status };

        AssertError(Evaluate(snapshot, Download, Quarantine), ErrorCodes.Common.ResourceNotFound);
    }

    [TestCase(SpaceStatus.Archived, MountStatus.Active, TestName = "FL-03-07 {m}{a}")]
    [TestCase(SpaceStatus.Active, MountStatus.Archived, TestName = "FL-03-07 {m}{a}")]
    [TestCase(SpaceStatus.Archived, MountStatus.Archived, TestName = "FL-03-07 {m}{a}")]
    public void Evaluate_ShouldAllowArchivedScopes(SpaceStatus space, MountStatus mount)
    {
        var snapshot = Snapshot() with { SpaceStatus = space, MountStatus = mount };

        var target = Allow(snapshot, Download, Quarantine);

        Assert.That(target.SpaceId, Is.EqualTo(snapshot.File.SpaceId));
        Assert.That(target.MountId, Is.EqualTo(snapshot.File.MountId));
        Assert.That(target.MalwareWarning, Is.False);
    }

    [TestCase(ContentLifecycleStatus.Purging, ErrorCodes.Common.ResourceNotFound, TestName = "FL-03-08 {m}{a}")]
    [TestCase(ContentLifecycleStatus.Purged, ErrorCodes.Common.ResourceNotFound, TestName = "FL-03-08 {m}{a}")]
    [TestCase(ContentLifecycleStatus.Trashing, ErrorCodes.File.InvalidStatus, TestName = "FL-03-09 {m}{a}")]
    [TestCase(ContentLifecycleStatus.Trashed, ErrorCodes.File.InvalidStatus, TestName = "FL-03-09 {m}{a}")]
    [TestCase(ContentLifecycleStatus.Restoring, ErrorCodes.File.InvalidStatus, TestName = "FL-03-09 {m}{a}")]
    public void Evaluate_ShouldRejectInactiveFiles(ContentLifecycleStatus status, string code)
    {
        AssertError(Evaluate(Snapshot(status: status), Download, Quarantine), code);
    }

    [TestCase(0, ContentLifecycleStatus.Trashing, Thumbnail, TestName = "FL-03-10 {m}{a}")]
    [TestCase(0, ContentLifecycleStatus.Trashed, Thumbnail, TestName = "FL-03-10 {m}{a}")]
    [TestCase(0, ContentLifecycleStatus.Restoring, Thumbnail, TestName = "FL-03-10 {m}{a}")]
    [TestCase(1, ContentLifecycleStatus.Trashing, Share, TestName = "FL-03-11 {m}{a}")]
    [TestCase(2, ContentLifecycleStatus.Trashing, Share, TestName = "FL-03-11 {m}{a}")]
    public void Evaluate_ShouldRequireEveryAncestorToBeActive(
        int index, ContentLifecycleStatus status, FileAccessPurpose purpose)
    {
        var chain = Ancestors();
        chain[index] = chain[index] with { Status = status };

        AssertError(Evaluate(Snapshot(ancestors: chain), purpose, Quarantine), ErrorCodes.File.InvalidStatus);
    }

    [TestCase(TestName = "FL-03-12 {m}")]
    public void Evaluate_ShouldAllowRootFileWithEmptyAncestry()
    {
        var target = Allow(Snapshot(), Preview, Quarantine);

        Assert.That(target.AncestorFolderIds, Is.Empty);
    }

    [TestCase(true, TestName = "FL-03-13 {m}{a}")]
    [TestCase(false, TestName = "FL-03-13 {m}{a}")]
    public void Evaluate_ShouldRejectInactivePathBeforeMalware(bool fileTrashed)
    {
        var snapshot = fileTrashed
            ? Snapshot(FileScanStatus.Malicious, ContentLifecycleStatus.Trashed)
            : Snapshot(FileScanStatus.Malicious, ancestors: [Ancestor(53, ContentLifecycleStatus.Trashing)]);

        AssertError(Evaluate(snapshot, Download, Quarantine), ErrorCodes.File.InvalidStatus);
    }

    [TestCase(MalwareResponseLevel.Warn, Download, FileAccessStatus.Warning, TestName = "FL-03-14 {m}{a}")]
    [TestCase(MalwareResponseLevel.Warn, Preview, FileAccessStatus.Warning, TestName = "FL-03-14 {m}{a}")]
    [TestCase(MalwareResponseLevel.Warn, Thumbnail, FileAccessStatus.Warning, TestName = "FL-03-14 {m}{a}")]
    [TestCase(MalwareResponseLevel.Warn, Share, FileAccessStatus.Warning, TestName = "FL-03-14 {m}{a}")]
    [TestCase(MalwareResponseLevel.Restrict, Download, FileAccessStatus.Restricted, TestName = "FL-03-15 {m}{a}")]
    public void Evaluate_ShouldWarnOnAllowedMaliciousFile(
        MalwareResponseLevel level, FileAccessPurpose purpose, FileAccessStatus expected)
    {
        var target = Allow(Snapshot(FileScanStatus.Malicious), purpose, new(true, level));

        Assert.That(target.AccessStatus, Is.EqualTo(expected));
        Assert.That(target.MalwareWarning, Is.True);
    }

    [TestCase(Preview, TestName = "FL-03-16 {m}{a}")]
    [TestCase(Thumbnail, TestName = "FL-03-16 {m}{a}")]
    [TestCase(Share, TestName = "FL-03-16 {m}{a}")]
    public void Evaluate_ShouldBlockRestrictedAccess(FileAccessPurpose purpose)
    {
        var result = Evaluate(Snapshot(FileScanStatus.Malicious), purpose, new(true, MalwareResponseLevel.Restrict));

        AssertError(result, ErrorCodes.File.MalwareRestricted);
    }

    [TestCase(Download, TestName = "FL-03-17 {m}{a}")]
    [TestCase(Preview, TestName = "FL-03-17 {m}{a}")]
    [TestCase(Thumbnail, TestName = "FL-03-17 {m}{a}")]
    [TestCase(Share, TestName = "FL-03-17 {m}{a}")]
    public void Evaluate_ShouldBlockQuarantinedFiles(FileAccessPurpose purpose)
    {
        AssertError(Evaluate(Snapshot(FileScanStatus.Malicious), purpose, Quarantine), ErrorCodes.File.Quarantined);
    }

    [TestCaseSource(nameof(AllowedWithoutWarning))]
    public void Evaluate_ShouldAllowWithoutChangingScanOrRelease(
        FileScanStatus status, DateTimeOffset? releasedAt, bool enabled, MalwareResponseLevel level, FileAccessPurpose purpose)
    {
        var snapshot = Snapshot(status, releasedAt: releasedAt);
        var updatedAt = snapshot.File.UpdatedAt;

        var target = Allow(snapshot, purpose, new(enabled, level));

        Assert.That(target.AccessStatus, Is.EqualTo(FileAccessStatus.Available));
        Assert.That(target.MalwareWarning, Is.False);
        Assert.That(snapshot.File.ScanStatus, Is.EqualTo(status));
        Assert.That(snapshot.File.MalwareReleasedAt, Is.EqualTo(releasedAt));
        Assert.That(snapshot.File.Version, Is.EqualTo(8));
        Assert.That(snapshot.File.UpdatedAt, Is.EqualTo(updatedAt));
    }

    [TestCase(true, TestName = "FL-03-21 {m}{a}")]
    [TestCase(false, TestName = "FL-03-21 {m}{a}")]
    public void Evaluate_ShouldCopyFileAndParentToRootIds(bool hasMetadata)
    {
        var chain = Ancestors();
        var snapshot = Snapshot(ancestors: chain, hasMetadata: hasMetadata);
        var file = snapshot.File;

        var target = Allow(snapshot, Share, Quarantine);
        chain[0] = Ancestor(99);

        Assert.That(target.FileId, Is.EqualTo(file.Id));
        Assert.That(target.FilePublicId, Is.EqualTo(file.PublicId));
        Assert.That(target.SpaceId, Is.EqualTo(file.SpaceId));
        Assert.That(target.MountId, Is.EqualTo(file.MountId));
        Assert.That(target.Name, Is.EqualTo(file.Name));
        Assert.That(target.SizeBytes, Is.EqualTo(file.SizeBytes));
        Assert.That(target.MimeType, Is.EqualTo(file.MimeType));
        Assert.That(target.Sha256Checksum, Is.EqualTo(file.Sha256Checksum));
        Assert.That(target.StorageProvider, Is.EqualTo(file.StorageProvider));
        Assert.That(target.StorageObjectKey, Is.EqualTo(file.StorageObjectKey));
        Assert.That(target.Version, Is.EqualTo(8));
        Assert.That(target.AncestorFolderIds, Is.EqualTo(new long[] { 53, 42, 17 }));
        Assert.That(target.MalwareWarning, Is.False);
    }

    [TestCase(TestName = "FL-03-22 {m}")]
    public void Evaluate_ShouldApplyCurrentLevelToEachDownload()
    {
        var snapshot = Snapshot(FileScanStatus.Malicious);
        var first = Allow(snapshot, Download, new(true, MalwareResponseLevel.Restrict));
        var next = Evaluate(snapshot, Download, Quarantine);

        Assert.That(first.MalwareWarning, Is.True);
        AssertError(next, ErrorCodes.File.Quarantined);
    }

    private static IEnumerable<TestCaseData> AllowedWithoutWarning()
    {
        foreach (var purpose in Enum.GetValues<FileAccessPurpose>())
        {
            foreach (var status in new[] { FileScanStatus.Pending, FileScanStatus.Passed, FileScanStatus.Failed, FileScanStatus.Skipped })
            {
                yield return new TestCaseData(status, null, true, MalwareResponseLevel.Quarantine, purpose)
                    .SetName($"FL-03-18 {{m}}({status},{purpose})");
            }

            foreach (var level in Enum.GetValues<MalwareResponseLevel>())
            {
                yield return new TestCaseData(FileScanStatus.Malicious, AdminFileTestData.ReleasedAt, true, level, purpose)
                    .SetName($"FL-03-19 {{m}}({level},{purpose})");
                yield return new TestCaseData(FileScanStatus.Malicious, null, false, level, purpose)
                    .SetName($"FL-03-20 {{m}}({level},{purpose})");
            }
        }
    }

    private static FileAccessReadSnapshot Snapshot(
        FileScanStatus scanStatus = FileScanStatus.Passed,
        ContentLifecycleStatus status = ContentLifecycleStatus.Active,
        FolderAncestor[]? ancestors = null,
        DateTimeOffset? releasedAt = null,
        bool hasMetadata = true)
    {
        var parent = ancestors is { Length: > 0 } ? FolderTestData.Snapshot(ancestors[0].Id) : null;
        var file = AdminFileTestData.StoredFile(parent: parent, status: status, scanStatus: scanStatus,
            malwareReleasedAt: releasedAt, version: 8, mimeType: hasMetadata ? "application/pdf" : null,
            checksum: hasMetadata ? FileTestData.Checksum : null).File;
        return new FileAccessReadSnapshot(file, ancestors ?? [], SpaceStatus.Active, MountStatus.Active);
    }

    private static FolderAncestor[] Ancestors() => [Ancestor(53), Ancestor(42), Ancestor(17)];

    private static FolderAncestor Ancestor(long id, ContentLifecycleStatus status = ContentLifecycleStatus.Active) =>
        new(id, PublicId(400_000 + id), $"Folder {id}", status);

    private static FileAccessTarget Allow(FileAccessReadSnapshot snapshot, FileAccessPurpose purpose, MalwareScanPolicy policy)
    {
        var result = Evaluate(snapshot, purpose, policy);
        Assert.That(result.IsSuccess, Is.True);
        return result.Value;
    }

    private static void AssertError(Result<FileAccessTarget> result, string code)
    {
        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors.Single().Metadata[CloudSharpError.ErrorCodeMetadataKey], Is.EqualTo(code));
    }
}
