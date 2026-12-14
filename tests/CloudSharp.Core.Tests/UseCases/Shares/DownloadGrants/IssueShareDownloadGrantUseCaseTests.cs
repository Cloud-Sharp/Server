using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Abstractions.Storage;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Tokens;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Downloads;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.ShareLinks;
using CloudSharp.Core.Domain.Spaces;
using FluentResults;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using static CloudSharp.Core.Tests.UseCases.Files.FileTestData;
using static CloudSharp.Core.Tests.UseCases.Shares.ShareTestData;
using FolderData = CloudSharp.Core.Tests.UseCases.Folders.FolderTestData;
using File = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Core.Tests.UseCases.Shares.DownloadGrants;

[TestFixture]
public sealed class IssueShareDownloadGrantUseCaseTests
{
    [TestCase(DownloadGrantPurpose.Download)]
    [TestCase(DownloadGrantPurpose.Preview)]
    public async Task ExecuteAsync_ShouldIssueVersionBoundGrantWithoutCountingDownload(DownloadGrantPurpose purpose)
    {
        // Arrange
        var harness = new PublicShareHarness();
        var link = StoredLink(policy: new(MaxDownloadCount: 1),
            completedCount: purpose == DownloadGrantPurpose.Preview ? 1 : 0);
        var file = SeedSharedFile(harness, link, scanStatus: FileScanStatus.Malicious);
        harness.Scan.Policy = new(true, MalwareResponseLevel.Warn);
        harness.Annotations.Seed(file.Id, new FileAnnotationSnapshot(FileAnalysisStatus.Completed, new("PDF"), false, []));
        var storage = new ObjectChecker();

        // Act
        var result = await harness.Issue(storage).ExecuteAsync(new(ShareToken, null, file.PublicId, purpose));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        var grant = harness.Grants.Registrations.Single();
        var issued = harness.Tokens.IssuedTokens.Single();
        Assert.That(result.Value.DownloadToken, Does.StartWith(TokenPrefixes.Get(TokenKind.DownloadGrant)));
        Assert.That(result.Value.DownloadToken, Is.EqualTo(issued.PlainToken));
        Assert.That(result.Value.ExpiresAt, Is.EqualTo(Now.AddMinutes(5)));
        Assert.That(result.Value.MalwareWarning, Is.True);
        Assert.That(harness.Files.PublicReads, Is.EqualTo(new[] { (link.MountId, file.PublicId) }));
        Assert.That(harness.Scan.ReadCount, Is.EqualTo(1));
        Assert.That(grant.TokenHash.Value, Is.EqualTo(issued.HashedToken));
        Assert.That(grant.ShareLinkId, Is.EqualTo(link.Id));
        Assert.That(grant.PolicyVersion, Is.EqualTo(link.Version));
        Assert.That(grant.Purpose, Is.EqualTo(purpose));
        Assert.That(grant.FileId, Is.EqualTo(file.Id));
        Assert.That(grant.FilePublicId, Is.EqualTo(file.PublicId));
        Assert.That(grant.IssuedAt, Is.EqualTo(Now));
        Assert.That(grant.ExpiresAt, Is.EqualTo(result.Value.ExpiresAt));
        Assert.That(storage.Checks, Is.EqualTo(new[] { (file.StorageProvider, file.StorageObjectKey) }));
        Assert.That(harness.Attempts, Is.Empty);
        Assert.That(harness.Completions, Is.Empty);
        Assert.That(harness.Touches, Is.EqualTo(new[] { (link.Id, Now) }));
    }

    [TestCase(DownloadGrantPurpose.Download, false, true, ErrorCodes.ShareLink.DownloadDisabled)]
    [TestCase(DownloadGrantPurpose.Download, true, true, ErrorCodes.ShareLink.LimitExceeded)]
    [TestCase(DownloadGrantPurpose.Preview, true, false, ErrorCodes.ShareLink.PreviewDisabled)]
    public async Task ExecuteAsync_ShouldEnforcePolicyBeforeReadingRequestedFile(
        DownloadGrantPurpose purpose, bool allowDownload, bool allowPreview, string errorCode)
    {
        // Arrange
        var harness = new PublicShareHarness();
        var policy = new ShareLinkPolicy(AllowDownload: allowDownload, AllowPreview: allowPreview, MaxDownloadCount: 1);
        harness.SeedLink(StoredLink(policy: policy, completedCount: 1));
        var storage = new ObjectChecker();

        // Act
        var result = await harness.Issue(storage).ExecuteAsync(new(ShareToken, null, SharedFilePublicId, purpose));

        // Assert
        AssertError(result, errorCode);
        Assert.That(harness.Files.PublicReads, Is.Empty);
        Assert.That(storage.Checks, Is.Empty);
        Assert.That(harness.Grants.Registrations, Is.Empty);
    }

    [Test]
    public async Task ExecuteAsync_ShouldMaskFileMovedOutsideShareRoot()
    {
        // Arrange
        var harness = new PublicShareHarness();
        var file = SeedSharedFile(harness, StoredLink(), inScope: false);
        var storage = new ObjectChecker();

        // Act
        var result = await harness.Issue(storage).ExecuteAsync(new(ShareToken, null, file.PublicId));

        // Assert
        AssertError(result, ErrorCodes.ShareLink.ItemNotFound);
        Assert.That(storage.Checks, Is.Empty);
        Assert.That(harness.Grants.Registrations, Is.Empty);
    }

    [TestCase(TestName = "FL-03-20 {m}")]
    public async Task ExecuteAsync_ShouldIssueWithoutWarningWhenScanningIsDisabled()
    {
        var harness = new PublicShareHarness();
        var file = SeedSharedFile(harness, StoredLink(), scanStatus: FileScanStatus.Malicious);
        harness.Scan.Policy = new(false, MalwareResponseLevel.Quarantine);

        var result = await harness.Issue(new ObjectChecker()).ExecuteAsync(new(ShareToken, null, file.PublicId));

        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value.MalwareWarning, Is.False);
        Assert.That(harness.Scan.ReadCount, Is.EqualTo(1));
    }

    [TestCase(true, TestName = "FL-03-23 {m}(file)")]
    [TestCase(false, TestName = "FL-03-24 {m}(scan policy)")]
    public async Task ExecuteAsync_ShouldPropagateAccessReadFailureBeforeStorage(bool failFileRead)
    {
        var harness = new PublicShareHarness();
        var file = SeedSharedFile(harness, StoredLink(), scanStatus: FileScanStatus.Malicious);
        var failure = CommonError.DependencyUnavailable();
        if (failFileRead)
        {
            harness.Files.Failure = failure;
        }
        else
        {
            harness.Scan.Failure = failure;
        }
        var storage = new ObjectChecker();

        var result = await harness.Issue(storage).ExecuteAsync(new(ShareToken, null, file.PublicId));

        Assert.That(result.Errors.Single(), Is.SameAs(failure));
        Assert.That(harness.Files.PublicReads, Has.Count.EqualTo(1));
        Assert.That(harness.Files.InternalReads, Is.Empty);
        Assert.That(harness.Scan.ReadCount, Is.EqualTo(failFileRead ? 0 : 1));
        Assert.That(storage.Checks, Is.Empty);
        Assert.That(harness.Grants.Registrations, Is.Empty);
        Assert.That(harness.Touches, Is.Empty);
    }

    [Test]
    public async Task ExecuteAsync_ShouldMaskFileOtherThanSharedFile()
    {
        // Arrange
        var harness = new PublicShareHarness();
        var file = StoredFile().File;
        SeedSharedFile(harness, StoredLink(target: ShareLinkTarget.File(file.SpaceId, file.MountId, file.Id)));
        var storage = new ObjectChecker();

        // Act
        var result = await harness.Issue(storage).ExecuteAsync(new(ShareToken, null, PublicId(450_999)));

        // Assert
        AssertError(result, ErrorCodes.ShareLink.ItemNotFound);
        Assert.That(storage.Checks, Is.Empty);
        Assert.That(harness.Grants.Registrations, Is.Empty);
        Assert.That(harness.Touches, Is.Empty);
    }

    [TestCaseSource(nameof(UnavailableFolderFiles))]
    public async Task ExecuteAsync_ShouldMaskUnavailableFileInSharedFolder(
        FileAccessReadSnapshot? snapshot, MalwareResponseLevel responseLevel)
    {
        // Arrange
        var harness = new PublicShareHarness();
        var link = StoredLink();
        harness.SeedLink(link, folder: FolderData.Snapshot(101));
        harness.Files.Snapshot = snapshot;
        harness.Scan.Policy = new(true, responseLevel);
        var storage = new ObjectChecker();

        // Act
        var result = await harness.Issue(storage).ExecuteAsync(new(ShareToken, null, SharedFilePublicId));

        // Assert
        AssertError(result, ErrorCodes.ShareLink.ItemNotFound);
        Assert.That(harness.Files.PublicReads, Is.EqualTo(new[] { (link.MountId, SharedFilePublicId) }));
        Assert.That(storage.Checks, Is.Empty);
        Assert.That(harness.Grants.Registrations, Is.Empty);
        Assert.That(harness.Touches, Is.Empty);
    }

    [TestCase(false, ErrorCodes.ShareLink.ItemNotFound)]
    [TestCase(true, ErrorCodes.ShareLink.NotFound)]
    public async Task ExecuteAsync_ShouldMaskMissingStorageAtAppropriateScope(bool fileLink, string errorCode)
    {
        // Arrange
        var harness = new PublicShareHarness();
        var file = StoredFile().File;
        var link = StoredLink(target: fileLink ? ShareLinkTarget.File(file.SpaceId, file.MountId, file.Id) : null);
        file = SeedSharedFile(harness, link);
        var storage = new ObjectChecker(exists: false);

        // Act
        var result = await harness.Issue(storage).ExecuteAsync(new(ShareToken, null, file.PublicId));

        // Assert
        AssertError(result, errorCode);
        Assert.That(storage.Checks, Has.Count.EqualTo(1));
        Assert.That(harness.Grants.Registrations, Is.Empty);
        Assert.That(harness.Touches, Is.Empty);
    }

    [Test]
    public async Task ExecuteAsync_ShouldRejectPreviewBeforeMetadataIsAvailable()
    {
        // Arrange
        var harness = new PublicShareHarness();
        var file = SeedSharedFile(harness, StoredLink(policy: new(AllowPreview: true)));
        var storage = new ObjectChecker();

        // Act
        var result = await harness.Issue(storage).ExecuteAsync(new(
            ShareToken, null, file.PublicId, DownloadGrantPurpose.Preview));

        // Assert
        AssertError(result, ErrorCodes.Download.PreviewUnsupported);
        Assert.That(harness.Grants.Registrations, Is.Empty);
    }

    [Test]
    public async Task ExecuteAsync_ShouldReturnDependencyFailureWithoutRecordingAccess()
    {
        // Arrange
        var harness = new PublicShareHarness();
        var file = SeedSharedFile(harness, StoredLink());
        harness.Grants.StoreFailure = CommonError.DependencyUnavailable();

        // Act
        var result = await harness.Issue(new ObjectChecker()).ExecuteAsync(new(ShareToken, null, file.PublicId));

        // Assert
        AssertError(result, ErrorCodes.Common.DependencyUnavailable);
        Assert.That(harness.Touches, Is.Empty);
        Assert.That(harness.Attempts, Is.Empty);
    }

    private static IEnumerable<TestCaseData> UnavailableFolderFiles()
    {
        var root = FolderData.Snapshot(101);
        yield return new TestCaseData(null, MalwareResponseLevel.Warn)
            .SetName("{m}(file does not exist in the link mount)");
        yield return new TestCaseData(
                SharedFolderFile(StoredFile(parent: root, status: ContentLifecycleStatus.Trashed,
                    scanStatus: FileScanStatus.Passed).File, FolderData.AncestorChain(root, [])),
                MalwareResponseLevel.Warn)
            .SetName("{m}(file is in the trash)");
        var trashingFolder = FolderData.Snapshot(102, parent: root, status: ContentLifecycleStatus.Trashing);
        yield return new TestCaseData(
                SharedFolderFile(StoredFile(parent: trashingFolder, scanStatus: FileScanStatus.Passed).File,
                    FolderData.AncestorChain(trashingFolder, [root])),
                MalwareResponseLevel.Warn)
            .SetName("{m}(file ancestor below the share root is being trashed)");
        yield return new TestCaseData(
                SharedFolderFile(StoredFile(parent: root, scanStatus: FileScanStatus.Malicious).File,
                    FolderData.AncestorChain(root, [])),
                MalwareResponseLevel.Restrict)
            .SetName("{m}(file is blocked by the current scan policy)");
    }

    private static FileAccessReadSnapshot SharedFolderFile(File file, IReadOnlyList<FolderAncestor> ancestors) =>
        new(file, ancestors, SpaceStatus.Active, MountStatus.Active);

    private static File SeedSharedFile(
        PublicShareHarness harness, ShareLink link, bool inScope = true, FileScanStatus scanStatus = FileScanStatus.Passed)
    {
        var root = FolderData.Snapshot(101);
        var fileLink = link.Target.Type == ShareLinkTargetType.File;
        var parent = inScope ? root : FolderData.Snapshot(102);
        var file = StoredFile(parent: parent, scanStatus: scanStatus).File;
        var ancestors = FolderData.AncestorChain(parent, []);
        harness.SeedLink(link, fileLink ? null : root, fileLink ? file : null, fileLink ? ancestors : []);
        harness.Files.Snapshot = new(file, ancestors, SpaceStatus.Active, MountStatus.Active);
        return file;
    }

    private sealed class ObjectChecker(bool exists = true) : IFileStorageObjectChecker
    {
        public List<(string Provider, string Key)> Checks { get; } = [];

        public Task<Result<bool>> ExistsAsync(
            string storageProvider, string storageObjectKey, CancellationToken cancellationToken = default)
        {
            Checks.Add((storageProvider, storageObjectKey));
            return Task.FromResult(Result.Ok(exists));
        }
    }
}
