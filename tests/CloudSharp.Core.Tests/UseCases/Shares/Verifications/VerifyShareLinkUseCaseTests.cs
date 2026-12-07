using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.ShareLinks;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.UseCases.Shares.Dtos;
using CloudSharp.Core.UseCases.Shares.Verifications;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using static CloudSharp.Core.Tests.UseCases.Files.FileTestData;
using static CloudSharp.Core.Tests.UseCases.Shares.ShareTestData;
using FolderData = CloudSharp.Core.Tests.UseCases.Folders.FolderTestData;

namespace CloudSharp.Core.Tests.UseCases.Shares.Verifications;

[TestFixture]
public sealed class VerifyShareLinkUseCaseTests
{
    [Test]
    public async Task ExecuteAsync_ShouldReturnPublicFileAndIgnoreAccessRecordingFailure()
    {
        // Arrange
        var harness = new PublicShareHarness { TouchFailure = CommonError.DependencyUnavailable() };
        var file = StoredFile(scanStatus: FileScanStatus.Malicious).File;
        var link = StoredLink(
            policy: new(AllowPreview: true, MaxDownloadCount: 1),
            target: ShareLinkTarget.File(file.SpaceId, file.MountId, file.Id),
            passwordHash: harness.Passwords.Hash(Password), completedCount: 1);
        harness.SeedLink(link, file: file, spaceStatus: SpaceStatus.Archived, mountStatus: MountStatus.Archived);
        harness.Scan.Policy = new(true, MalwareResponseLevel.Warn);
        harness.Annotations.Seed(file.Id, new FileAnnotationSnapshot(FileAnalysisStatus.Completed, new("PDF"), false, []));

        // Act
        var result = await harness.Verify.ExecuteAsync(new(ShareToken, Password));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(harness.HashReads, Is.EqualTo(new[] { ShareTokenHash }));
        Assert.That(harness.Passwords.VerifiedInputs, Is.EqualTo(new[] { Password }));
        Assert.That(harness.Touches, Is.EqualTo(new[] { (link.Id, Now) }));
        Assert.That(result.Value.PasswordProtected, Is.True);
        Assert.That(result.Value.AllowDownload, Is.True);
        Assert.That(result.Value.TargetName, Is.EqualTo(file.Name));
        var entry = result.Value.File;
        Assert.That(entry, Is.Not.Null);
        Assert.That(entry!.PublicId, Is.EqualTo(file.PublicId));
        Assert.That(entry.DownloadAvailable, Is.False);
        Assert.That(entry.PreviewAvailable, Is.True);
        Assert.That(entry.PreviewKind, Is.EqualTo("PDF"));
        Assert.That(entry.MalwareWarning, Is.True);
    }

    [Test]
    public async Task ExecuteAsync_ShouldReturnFolderLinkWithoutFileEntry()
    {
        // Arrange
        var harness = new PublicShareHarness();
        var link = StoredLink(policy: new("Review", Now.AddDays(1), AllowPreview: false));
        harness.SeedLink(link, folder: FolderData.Snapshot(101, "Shared"));

        // Act
        var result = await harness.Verify.ExecuteAsync(new(ShareToken));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value, Is.EqualTo(new PublicShareDto(
            ShareLinkTargetType.Folder, "Shared", false, false, true, Now.AddDays(1), null)));
        Assert.That(harness.Passwords.VerifiedInputs, Is.Empty);
        Assert.That(harness.Touches, Is.EqualTo(new[] { (link.Id, Now) }));
    }

    [TestCaseSource(typeof(ShareTestData), nameof(InaccessibleShareRoots))]
    public async Task ExecuteAsync_ShouldMaskInaccessibleTargetAfterPasswordCheck(
        FolderReadSnapshot root, IReadOnlyList<FolderAncestor> ancestors)
    {
        // Arrange
        var harness = new PublicShareHarness();
        var link = StoredLink(passwordHash: harness.Passwords.Hash(Password));
        harness.SeedLink(link, folder: root, ancestors: ancestors);

        // Act
        var result = await harness.Verify.ExecuteAsync(new(ShareToken, Password));

        // Assert
        AssertError(result, ErrorCodes.ShareLink.NotFound);
        Assert.That(harness.Passwords.VerifiedInputs, Is.EqualTo(new[] { Password }));
        Assert.That(harness.Touches, Is.Empty);
    }

    [TestCase(SpaceStatus.Deleting)]
    [TestCase(SpaceStatus.Deleted)]
    public async Task ExecuteAsync_ShouldMaskLinkOfDeletedSpaceBeforePasswordCheck(SpaceStatus spaceStatus)
    {
        // Arrange
        var harness = new PublicShareHarness();
        harness.SeedLink(StoredLink(passwordHash: harness.Passwords.Hash(Password)), spaceStatus: spaceStatus);

        // Act
        var result = await harness.Verify.ExecuteAsync(new(ShareToken, Password));

        // Assert
        AssertError(result, ErrorCodes.ShareLink.NotFound);
        Assert.That(harness.Passwords.VerifiedInputs, Is.Empty);
        Assert.That(harness.Touches, Is.Empty);
    }

    [TestCase(null, ErrorCodes.ShareLink.PasswordRequired)]
    [TestCase("wrong password", ErrorCodes.ShareLink.PasswordInvalid)]
    public async Task ExecuteAsync_ShouldCheckPasswordBeforeExposingTargetState(string? password, string errorCode)
    {
        // Arrange
        var harness = new PublicShareHarness();
        var link = StoredLink(passwordHash: harness.Passwords.Hash(Password));
        var folder = FolderData.Snapshot(101, status: ContentLifecycleStatus.Trashed);
        harness.SeedLink(link, folder: folder);

        // Act
        var result = await harness.Verify.ExecuteAsync(new(ShareToken, password));

        // Assert
        AssertError(result, errorCode);
        Assert.That(harness.Touches, Is.Empty);
    }

    [TestCase(ShareLinkStatus.Disabled, false)]
    [TestCase(ShareLinkStatus.Revoked, false)]
    [TestCase(ShareLinkStatus.Expired, false)]
    [TestCase(ShareLinkStatus.Active, true)]
    public async Task ExecuteAsync_ShouldMaskInactiveLink(ShareLinkStatus storedStatus, bool elapsed)
    {
        // Arrange
        var harness = new PublicShareHarness();
        harness.SeedLink(StoredLink(storedStatus, policy: elapsed ? new(ExpiresAt: Now) : null));

        // Act
        var result = await harness.Verify.ExecuteAsync(new(ShareToken));

        // Assert
        AssertError(result, ErrorCodes.ShareLink.NotFound);
        Assert.That(harness.Touches, Is.Empty);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ExecuteAsync_ShouldMaskMissingOrMalformedToken(bool malformed)
    {
        // Arrange
        var harness = new PublicShareHarness();
        var query = new VerifyShareLinkQuery(malformed ? "malformed-token" : ShareToken);

        // Act
        var result = await harness.Verify.ExecuteAsync(query);

        // Assert
        AssertError(result, ErrorCodes.ShareLink.NotFound);
        Assert.That(harness.HashReads.Count, Is.EqualTo(malformed ? 0 : 1));
        Assert.That(harness.Touches, Is.Empty);
    }

    [Test]
    public async Task ExecuteAsync_ShouldMaskFileBlockedByCurrentScanPolicy()
    {
        // Arrange
        var harness = new PublicShareHarness();
        var file = StoredFile(scanStatus: FileScanStatus.Malicious).File;
        var link = StoredLink(target: ShareLinkTarget.File(file.SpaceId, file.MountId, file.Id));
        harness.SeedLink(link, file: file);
        harness.Scan.Policy = new(true, MalwareResponseLevel.Restrict);

        // Act
        var result = await harness.Verify.ExecuteAsync(new(ShareToken));

        // Assert
        AssertError(result, ErrorCodes.ShareLink.NotFound);
        Assert.That(harness.Touches, Is.Empty);
    }

    [TestCase("")]
    [TestCase(" ")]
    public async Task ExecuteAsync_ShouldRejectInvalidPasswordBeforeLookup(string password)
    {
        // Arrange
        var harness = new PublicShareHarness();

        // Act
        var result = await harness.Verify.ExecuteAsync(new(ShareToken, password));

        // Assert
        AssertValidationError(result, ErrorCodes.User.PasswordInvalid, nameof(VerifyShareLinkQuery.Password));
        Assert.That(harness.HashedTokens, Is.Empty);
        Assert.That(harness.HashReads, Is.Empty);
        Assert.That(harness.Touches, Is.Empty);
    }
}
