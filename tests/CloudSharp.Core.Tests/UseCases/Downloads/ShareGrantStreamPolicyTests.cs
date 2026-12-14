using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Downloads;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.ShareLinks;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.Tests.UseCases.Shares;
using CloudSharp.Core.UseCases.Downloads;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using static CloudSharp.Core.Tests.UseCases.Files.FileTestData;
using static CloudSharp.Core.Tests.UseCases.Shares.ShareTestData;
using FolderData = CloudSharp.Core.Tests.UseCases.Folders.FolderTestData;

namespace CloudSharp.Core.Tests.UseCases.Downloads;

[TestFixture]
public sealed class ShareGrantStreamPolicyTests
{
    [TestCase(TestName = "FL-03-02 {m}")]
    public async Task CheckAsync_ShouldReadGrantFileByInternalId()
    {
        var harness = new PublicShareHarness();
        var grant = SeedGrant(harness, StoredLink());

        var result = await harness.Stream.CheckAsync(grant);

        Assert.That(result.IsSuccess, Is.True);
        Assert.That(harness.Files.InternalReads, Is.EqualTo(new[] { grant.FileId }));
        Assert.That(harness.Files.PublicReads, Is.Empty);
        Assert.That(harness.Scan.ReadCount, Is.EqualTo(1));
    }

    [TestCase(true, TestName = "FL-03-05 {m}(different public ID)")]
    [TestCase(false, TestName = "FL-03-05 {m}(different internal ID)")]
    public async Task CheckAsync_ShouldRejectGrantIdentityMismatchBeforeScan(bool changePublicId)
    {
        var harness = new PublicShareHarness();
        var grant = SeedGrant(harness, StoredLink());
        var mismatched = changePublicId
            ? grant with { FilePublicId = PublicId(450_999) }
            : grant with { FileId = grant.FileId + 1 };

        var result = await harness.Stream.CheckAsync(mismatched);

        AssertError(result, ErrorCodes.Download.FileUnavailable);
        Assert.That(harness.Files.InternalReads, Is.EqualTo(new[] { mismatched.FileId }));
        Assert.That(harness.Files.PublicReads, Is.Empty);
        Assert.That(harness.Scan.ReadCount, Is.Zero);
        Assert.That(harness.Grants.AttemptMarks, Is.Empty);
    }

    [TestCase(null, TestName = "FL-03-03 {m}(missing)")]
    [TestCase(ContentLifecycleStatus.Purging, TestName = "FL-03-08 {m}{a}")]
    [TestCase(ContentLifecycleStatus.Purged, TestName = "FL-03-08 {m}{a}")]
    public async Task CheckAsync_ShouldMaskUnavailableFileBeforeScan(ContentLifecycleStatus? status)
    {
        var harness = new PublicShareHarness();
        var grant = SeedGrant(harness, StoredLink());
        harness.Files.Snapshot = status.HasValue
            ? harness.Files.Snapshot! with { File = StoredFile(parent: FolderData.Snapshot(101), status: status.Value).File }
            : null;

        var result = await harness.Stream.CheckAsync(grant);

        AssertError(result, ErrorCodes.Download.FileUnavailable);
        Assert.That(harness.Scan.ReadCount, Is.Zero);
        Assert.That(harness.Attempts, Is.Empty);
    }

    [TestCase(true, TestName = "FL-03-23 {m}(file)")]
    [TestCase(false, TestName = "FL-03-24 {m}(scan policy)")]
    public async Task CheckAsync_ShouldPropagateAccessReadFailureBeforeCounting(bool failFileRead)
    {
        var harness = new PublicShareHarness();
        var grant = SeedGrant(harness, StoredLink());
        var failure = CommonError.DependencyUnavailable();
        if (failFileRead)
        {
            harness.Files.Failure = failure;
        }
        else
        {
            harness.Scan.Failure = failure;
        }

        var result = await harness.Stream.CheckAsync(grant);

        Assert.That(result.Errors.Single(), Is.SameAs(failure));
        Assert.That(harness.Files.InternalReads, Is.EqualTo(new[] { grant.FileId }));
        Assert.That(harness.Files.PublicReads, Is.Empty);
        Assert.That(harness.Scan.ReadCount, Is.EqualTo(failFileRead ? 0 : 1));
        Assert.That(harness.Grants.AttemptMarks, Is.Empty);
        Assert.That(harness.Attempts, Is.Empty);
    }

    [TestCase(false, TestName = "FL-03-22 {m}(more restrictive policy)")]
    [TestCase(true, TestName = "FL-03-22 {m}(ancestor enters trash)")]
    public async Task CheckAsync_ShouldReevaluateSharedFileForEachRange(bool trashAncestor)
    {
        var harness = new PublicShareHarness();
        var grant = SeedGrant(harness, StoredLink()) with { AttemptRecorded = true };
        var stream = harness.Stream;
        var root = FolderData.Snapshot(101);
        var parent = FolderData.Snapshot(102, parent: root);
        var file = StoredFile(parent: parent, scanStatus: FileScanStatus.Malicious);
        harness.Files.Snapshot = FileSnapshot(file, FolderData.AncestorChain(parent, [root]));
        harness.Scan.Policy = new(true, MalwareResponseLevel.Warn);

        var first = await stream.CheckAsync(grant);
        if (trashAncestor)
        {
            var trashing = FolderData.Snapshot(102, parent: root, status: ContentLifecycleStatus.Trashing);
            harness.Files.Snapshot = FileSnapshot(file, FolderData.AncestorChain(trashing, [root]));
        }
        else
        {
            harness.Scan.Policy = new(true, MalwareResponseLevel.Restrict);
        }
        var next = await stream.CheckAsync(grant);

        Assert.That(first.IsSuccess, Is.True);
        AssertError(next, ErrorCodes.Download.FileUnavailable);
        Assert.That(harness.Files.InternalReads, Is.EqualTo(new[] { grant.FileId, grant.FileId }));
        Assert.That(harness.Scan.ReadCount, Is.EqualTo(trashAncestor ? 1 : 2));
        Assert.That(harness.Attempts, Is.Empty);
    }

    [Test]
    public async Task CheckAsync_ShouldRecheckPolicyVersionOnEachRangeRequest()
    {
        // Arrange
        var harness = new PublicShareHarness();
        var link = StoredLink();
        var grant = SeedGrant(harness, link) with { AttemptRecorded = true };
        var policy = harness.Stream;

        // Act
        var first = await policy.CheckAsync(grant);
        var changed = Copy(link);
        changed.UpdatePolicy(changed.Policy with { Title = "Different title" }, Now);
        harness.SeedLink(changed);
        var next = await policy.CheckAsync(grant);

        // Assert
        Assert.That(first.IsSuccess, Is.True);
        AssertError(next, ErrorCodes.Download.FileUnavailable);
        Assert.That(harness.IdReads, Is.EqualTo(new[] { link.Id, link.Id }));
        Assert.That(harness.Attempts, Is.Empty);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task CheckAsync_ShouldMaskReclassifiedOrMovedFile(bool moved)
    {
        // Arrange
        var harness = new PublicShareHarness();
        var link = StoredLink();
        var grant = SeedGrant(harness, link) with { AttemptRecorded = true };
        var policy = harness.Stream;

        // Act
        var first = await policy.CheckAsync(grant);
        var snapshot = harness.Files.Snapshot!;
        harness.Files.Snapshot = moved
            ? snapshot with { Ancestors = [] }
            : snapshot with { File = StoredFile(parent: FolderData.Snapshot(101), scanStatus: FileScanStatus.Malicious).File };
        harness.Scan.Policy = new(true, MalwareResponseLevel.Quarantine);
        var next = await policy.CheckAsync(grant);

        // Assert
        Assert.That(first.IsSuccess, Is.True);
        AssertError(next, ErrorCodes.Download.FileUnavailable);
        Assert.That(harness.Files.InternalReads, Is.EqualTo(new[] { grant.FileId, grant.FileId }));
    }

    [TestCaseSource(nameof(TrashedTargets))]
    public async Task CheckAsync_ShouldMaskTargetMovedToTrash(FolderReadSnapshot root, FileAccessReadSnapshot file)
    {
        // Arrange
        var harness = new PublicShareHarness();
        var link = StoredLink();
        var grant = SeedGrant(harness, link) with { AttemptRecorded = true };
        harness.SeedLink(link, folder: root);
        harness.Files.Snapshot = file;

        // Act
        var result = await harness.Stream.CheckAsync(grant);

        // Assert
        AssertError(result, ErrorCodes.Download.FileUnavailable);
        Assert.That(harness.Grants.AttemptMarks, Is.Empty);
        Assert.That(harness.Attempts, Is.Empty);
    }

    [TestCase(SpaceStatus.Deleting)]
    [TestCase(SpaceStatus.Deleted)]
    public async Task CheckAsync_ShouldMaskFileOfDeletedSpace(SpaceStatus spaceStatus)
    {
        // Arrange
        var harness = new PublicShareHarness();
        var link = StoredLink();
        var grant = SeedGrant(harness, link);
        harness.SeedLink(link, folder: FolderData.Snapshot(101), spaceStatus: spaceStatus);
        harness.Files.Snapshot = harness.Files.Snapshot! with { SpaceStatus = spaceStatus };

        // Act
        var result = await harness.Stream.CheckAsync(grant);

        // Assert
        AssertError(result, ErrorCodes.Download.FileUnavailable);
        Assert.That(harness.Grants.AttemptMarks, Is.Empty);
        Assert.That(harness.Attempts, Is.Empty);
    }

    [Test]
    public async Task CheckAsync_ShouldRejectGrantAfterTimeBasedExpiry()
    {
        // Arrange
        var harness = new PublicShareHarness();
        var expiresAt = Now.AddMinutes(1);
        var link = StoredLink(policy: new(ExpiresAt: expiresAt));
        var grant = SeedGrant(harness, link) with { AttemptRecorded = true };
        var policy = harness.Stream;

        // Act
        var first = await policy.CheckAsync(grant);
        harness.Clock.SetUtcNow(expiresAt);
        var next = await policy.CheckAsync(grant);

        // Assert
        Assert.That(first.IsSuccess, Is.True);
        AssertError(next, ErrorCodes.Download.FileUnavailable);
        Assert.That(harness.IdReads, Is.EqualTo(new[] { link.Id, link.Id }));
    }

    [Test]
    public async Task CheckAsync_ShouldRejectNewDownloadAtLimit()
    {
        // Arrange
        var harness = new PublicShareHarness();
        var link = StoredLink(policy: new(MaxDownloadCount: 1), completedCount: 1);
        var grant = SeedGrant(harness, link);

        // Act
        var result = await harness.Stream.CheckAsync(grant);

        // Assert
        AssertError(result, ErrorCodes.Download.FileUnavailable);
        Assert.That(harness.Grants.AttemptMarks, Is.Empty);
        Assert.That(harness.Attempts, Is.Empty);
    }

    [Test]
    public async Task CheckAsync_ShouldAllowResumingDownloadAtLimit()
    {
        // Arrange
        var harness = new PublicShareHarness();
        var link = StoredLink(policy: new(MaxDownloadCount: 1), completedCount: 1);
        var grant = SeedGrant(harness, link) with { AttemptRecorded = true };

        // Act
        var result = await harness.Stream.CheckAsync(grant);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(harness.Grants.AttemptMarks, Is.Empty);
        Assert.That(harness.Attempts, Is.Empty);
    }

    [Test]
    public async Task CheckAsync_ShouldCountAttemptAtMostOnceAndPermitTransferOnCounterFailure()
    {
        // Arrange
        var harness = new PublicShareHarness { AttemptFailure = CommonError.DependencyUnavailable() };
        var link = StoredLink();
        var grant = SeedGrant(harness, link);
        var policy = harness.Stream;

        // Act
        var first = await policy.CheckAsync(grant);
        var retry = await policy.CheckAsync(grant);

        // Assert
        Assert.That(first.IsSuccess, Is.True);
        Assert.That(retry.IsSuccess, Is.True);
        Assert.That(harness.Grants.AttemptMarks, Is.Not.Empty.And.All.EqualTo(grant.GrantId));
        Assert.That(harness.Attempts, Is.EqualTo(new[] { link.Id }));
        Assert.That(harness.Completions, Is.Empty);
    }

    [Test]
    public async Task RecordCompletionAsync_ShouldRequestConditionalIncrementAtMostOnce()
    {
        // Arrange
        var harness = new PublicShareHarness { CompletedIncremented = false };
        var link = StoredLink(policy: new(MaxDownloadCount: 1), completedCount: 1);
        var grant = SeedGrant(harness, link) with { AttemptRecorded = true };
        var policy = harness.Stream;

        // Act
        await policy.RecordCompletionAsync(grant);
        await policy.RecordCompletionAsync(grant);

        // Assert
        Assert.That(harness.Grants.CompletionMarks, Is.Not.Empty.And.All.EqualTo(grant.GrantId));
        Assert.That(harness.Completions, Is.EqualTo(new[] { link.Id }));
        Assert.That(harness.Attempts, Is.Empty);
    }

    [Test]
    public async Task CheckAsync_ShouldAllowPreviewAtLimitWithoutTrackingDownload()
    {
        // Arrange
        var harness = new PublicShareHarness();
        var link = StoredLink(policy: new(MaxDownloadCount: 1), completedCount: 1);
        var grant = SeedGrant(harness, link) with { Purpose = DownloadGrantPurpose.Preview };
        var policy = harness.Stream;

        // Act
        var result = await policy.CheckAsync(grant);
        await policy.RecordCompletionAsync(grant);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(harness.Grants.AttemptMarks, Is.Empty);
        Assert.That(harness.Grants.CompletionMarks, Is.Empty);
        Assert.That(harness.Attempts, Is.Empty);
        Assert.That(harness.Completions, Is.Empty);
    }

    private static IEnumerable<TestCaseData> TrashedTargets()
    {
        var root = FolderData.Snapshot(101);
        var trashedRoot = FolderData.Snapshot(101, status: ContentLifecycleStatus.Trashed);
        yield return new TestCaseData(
                trashedRoot,
                FileSnapshot(StoredFile(parent: trashedRoot, scanStatus: FileScanStatus.Passed),
                    FolderData.AncestorChain(trashedRoot, [])))
            .SetName("{m}(shared folder moved to the trash)");
        yield return new TestCaseData(
                root,
                FileSnapshot(StoredFile(parent: root, status: ContentLifecycleStatus.Trashed, scanStatus: FileScanStatus.Passed),
                    FolderData.AncestorChain(root, [])))
            .SetName("{m}(file moved to the trash)");
        var trashingFolder = FolderData.Snapshot(102, parent: root, status: ContentLifecycleStatus.Trashing);
        yield return new TestCaseData(
                root,
                FileSnapshot(StoredFile(parent: trashingFolder, scanStatus: FileScanStatus.Passed),
                    FolderData.AncestorChain(trashingFolder, [root])))
            .SetName("{m}(file ancestor below the share root is being trashed)");
    }

    private static FileAccessReadSnapshot FileSnapshot(FileReadSnapshot file, IReadOnlyList<FolderAncestor> ancestors) =>
        new(file.File, ancestors, SpaceStatus.Active, MountStatus.Active);

    private static ShareGrantStreamContext SeedGrant(PublicShareHarness harness, ShareLink link)
    {
        var root = FolderData.Snapshot(101);
        var file = StoredFile(parent: root, scanStatus: FileScanStatus.Passed).File;
        harness.SeedLink(link, folder: root);
        harness.Files.Snapshot = new(file, FolderData.AncestorChain(root, []), SpaceStatus.Active, MountStatus.Active);
        return new ShareGrantStreamContext(
            PublicId(73_001), link.Id, file.Id, file.PublicId, link.Version, DownloadGrantPurpose.Download, false);
    }
}
