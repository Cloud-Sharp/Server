using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.ShareLinks;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.UseCases.Shares.PolicyUpdates;
using CloudSharp.TestSupport.Fakes;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using static CloudSharp.Core.Tests.UseCases.Shares.ShareTestData;
using FolderData = CloudSharp.Core.Tests.UseCases.Folders.FolderTestData;

namespace CloudSharp.Core.Tests.UseCases.Shares.PolicyUpdates;

[TestFixture]
public sealed class UpdateShareLinkUseCaseTests
{
    [Test]
    public async Task ExecuteAsync_ShouldClearExplicitNullableFieldsAndPreserveOmittedPolicy()
    {
        // Arrange
        var harness = new ShareWriteHarness();
        var link = StoredLink(ShareLinkStatus.Disabled,
            policy: new("Legal review", Now.AddDays(2), AllowPreview: false, MaxDownloadCount: 5),
            passwordHash: "existing-password-hash", completedCount: 2);
        harness.Store.Detail = ReadSnapshot(link);
        var command = new UpdateShareLinkCommand(harness.Context, link.PublicId, link.Version,
            TitleChange: new(null), ExpiresAtChange: new(null), PasswordChange: new SharePasswordChange.Remove(),
            MaxDownloadCountChange: new(null));

        // Act
        var result = await harness.Update.ExecuteAsync(command);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        var update = harness.Store.Updates.Single();
        Assert.That(update.ExpectedVersion, Is.EqualTo(link.Version));
        Assert.That(update.Link.Policy, Is.EqualTo(new ShareLinkPolicy(AllowPreview: false, AllowDownload: true)));
        Assert.That(update.Link.PasswordHash, Is.Null);
        Assert.That(update.Link.Status, Is.EqualTo(ShareLinkStatus.Disabled));
        Assert.That(update.Link.UpdatedAt, Is.EqualTo(Now));
        Assert.That(result.Value.Version, Is.EqualTo(link.Version + 1));
        Assert.That(result.Value.ShareLink.PasswordProtected, Is.False);
        Assert.That(result.Value.ShareLink.CompletedDownloadCount, Is.EqualTo(link.DownloadCompletedCount));
        Assert.That(result.Value.ShareLink.LastAccessedAt, Is.EqualTo(link.LastAccessedAt));
        Assert.That(harness.Store.Events, Is.EqualTo(new[] { (ShareLinkEventKind.ShareLinkUpdated, link.PublicId) }));
        Assert.That(harness.Locks, Is.EqualTo(new[] { (harness.Context.MountId, ContentTreeLockMode.Shared) }));
        Assert.That(harness.WritesAtSave, Is.EqualTo(new[] { (0, 1, 1) }));
        harness.AssertCommitted();
    }

    [Test]
    public async Task ExecuteAsync_ShouldReplacePasswordAndPreserveOmittedNullableFields()
    {
        // Arrange
        var harness = new ShareWriteHarness();
        var policy = new ShareLinkPolicy("Legal review", Now.AddDays(2), AllowPreview: false, MaxDownloadCount: 5);
        var link = StoredLink(policy: policy, passwordHash: new FakePasswordHasher().Hash(Password));
        harness.Store.Detail = ReadSnapshot(link);
        var command = new UpdateShareLinkCommand(harness.Context, link.PublicId, link.Version,
            PasswordChange: new SharePasswordChange.Set(Password));

        // Act
        var result = await harness.Update.ExecuteAsync(command);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        var updated = harness.Store.Updates.Single().Link;
        Assert.That(harness.PasswordHasher.HashedInputs, Is.EqualTo(new[] { Password }));
        Assert.That(harness.PasswordHasher.HashedInTransaction, Is.EqualTo(new[] { false }));
        Assert.That(updated.PasswordHash, Is.EqualTo(link.PasswordHash));
        Assert.That(updated.Policy, Is.EqualTo(policy));
        Assert.That(result.Value.Version, Is.EqualTo(link.Version + 1));
    }

    [Test]
    public async Task ExecuteAsync_ShouldReturnCurrentVersionWithoutSavingUnchangedPolicy()
    {
        // Arrange
        var harness = new ShareWriteHarness();
        var link = StoredLink();
        harness.Store.Detail = ReadSnapshot(link);
        var command = new UpdateShareLinkCommand(
            harness.Context, link.PublicId, link.Version, TitleChange: new($"  {link.Title}  "));

        // Act
        var result = await harness.Update.ExecuteAsync(command);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value.Version, Is.EqualTo(link.Version));
        Assert.That(result.Value.ShareLink.UpdatedAt, Is.EqualTo(link.UpdatedAt));
        Assert.That(harness.Store.DetailReads, Is.EqualTo(new[] { (harness.Context.MountId, link.PublicId) }));
        harness.AssertNoWrites();
    }

    [Test]
    public async Task ExecuteAsync_ShouldAllowRestrictedManagerToDisableDownload()
    {
        // Arrange
        var harness = new ShareWriteHarness(canDownload: false);
        var link = StoredLink();
        harness.Store.Detail = ReadSnapshot(link);
        var command = new UpdateShareLinkCommand(harness.Context, link.PublicId, link.Version, AllowDownload: false);

        // Act
        var result = await harness.Update.ExecuteAsync(command);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        var update = harness.Store.Updates.Single();
        Assert.That(update.Link.AllowDownload, Is.False);
        Assert.That(update.Link.AllowPreview, Is.False);
        Assert.That(result.Value.Version, Is.EqualTo(link.Version + 1));
        harness.AssertCommitted();
    }

    [Test]
    public async Task ExecuteAsync_ShouldRejectStaleVersionBeforeUnchangedPolicyCanSucceed()
    {
        // Arrange
        var harness = new ShareWriteHarness();
        var link = StoredLink();
        harness.Store.Detail = ReadSnapshot(link);
        var command = new UpdateShareLinkCommand(
            harness.Context, link.PublicId, link.Version - 1, TitleChange: new(link.Title));

        // Act
        var result = await harness.Update.ExecuteAsync(command);

        // Assert
        AssertError(result, ErrorCodes.Common.PreconditionFailed);
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ExecuteAsync_ShouldReturnResourceNotFound(bool otherMount)
    {
        // Arrange
        var harness = new ShareWriteHarness();
        var link = StoredLink(target: ShareLinkTarget.Folder(SpaceId, FolderData.MountId + 1, 101));
        harness.Store.Detail = otherMount ? ReadSnapshot(link) : null;
        var command = new UpdateShareLinkCommand(
            harness.Context, link.PublicId, link.Version, TitleChange: new("Revised title"));

        // Act
        var result = await harness.Update.ExecuteAsync(command);

        // Assert
        AssertError(result, ErrorCodes.Common.ResourceNotFound);
        Assert.That(harness.Store.DetailReads, Is.EqualTo(new[] { (harness.Context.MountId, link.PublicId) }));
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [TestCase(SpaceStatus.Archived, MountStatus.Active, ErrorCodes.Space.Archived)]
    [TestCase(SpaceStatus.Active, MountStatus.Archived, ErrorCodes.Mount.Archived)]
    public async Task ExecuteAsync_ShouldRejectLatestArchivedScope(
        SpaceStatus latestSpaceStatus, MountStatus latestMountStatus, string errorCode)
    {
        // Arrange
        var harness = new ShareWriteHarness(latestSpaceStatus) { LatestMountStatus = latestMountStatus };
        var link = StoredLink();
        harness.Store.Detail = ReadSnapshot(link);
        var command = new UpdateShareLinkCommand(
            harness.Context, link.PublicId, link.Version, TitleChange: new("Revised title"));

        // Act
        var result = await harness.Update.ExecuteAsync(command);

        // Assert
        AssertError(result, errorCode);
        Assert.That(harness.Locks, Is.EqualTo(new[] { (harness.Context.MountId, ContentTreeLockMode.Shared) }));
        Assert.That(harness.Store.DetailReads, Is.Empty);
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [Test]
    public async Task ExecuteAsync_ShouldRejectLimitBelowCompletedDownloads()
    {
        // Arrange
        var harness = new ShareWriteHarness();
        var link = StoredLink(completedCount: 3);
        harness.Store.Detail = ReadSnapshot(link);
        var command = new UpdateShareLinkCommand(
            harness.Context, link.PublicId, link.Version, MaxDownloadCountChange: new(2));

        // Act
        var result = await harness.Update.ExecuteAsync(command);

        // Assert
        AssertError(result, ErrorCodes.ShareLink.DownloadLimitTooSmall);
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [TestCase(ErrorCodes.Common.PreconditionFailed)]
    [TestCase(ErrorCodes.ShareLink.DownloadLimitTooSmall)]
    public async Task ExecuteAsync_ShouldRollbackAfterSaveConflict(string errorCode)
    {
        // Arrange
        var harness = new ShareWriteHarness();
        var link = StoredLink(completedCount: 2);
        harness.Store.Detail = ReadSnapshot(link);
        harness.UnitOfWork.SaveChangesFailureFactory = _ => ReadError(errorCode);
        var command = new UpdateShareLinkCommand(
            harness.Context, link.PublicId, link.Version, MaxDownloadCountChange: new(2));

        // Act
        var result = await harness.Update.ExecuteAsync(command);

        // Assert
        AssertError(result, errorCode);
        Assert.That(harness.Store.Updates.Single().ExpectedVersion, Is.EqualTo(link.Version));
        Assert.That(harness.WritesAtSave, Is.EqualTo(new[] { (0, 1, 1) }));
        harness.AssertRolledBack();
    }

    [Test]
    public async Task ExecuteAsync_ShouldRejectRetainedDownloadPermissionForRestrictedManager()
    {
        // Arrange
        var harness = new ShareWriteHarness(canDownload: false);
        var link = StoredLink();
        harness.Store.Detail = ReadSnapshot(link);
        var command = new UpdateShareLinkCommand(
            harness.Context, link.PublicId, link.Version, TitleChange: new("Revised title"));

        // Act
        var result = await harness.Update.ExecuteAsync(command);

        // Assert
        AssertError(result, ErrorCodes.Auth.SpacePermissionDenied);
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [Test]
    public async Task ExecuteAsync_ShouldRejectPreviewAbovePermissions()
    {
        // Arrange
        var harness = new ShareWriteHarness();
        var link = StoredLink();
        harness.Store.Detail = ReadSnapshot(link);
        var command = new UpdateShareLinkCommand(harness.Context, link.PublicId, link.Version, AllowPreview: true);

        // Act
        var result = await harness.Update.ExecuteAsync(command);

        // Assert
        AssertError(result, ErrorCodes.Auth.SpacePermissionDenied);
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [TestCase(ShareLinkStatus.Active, ErrorCodes.ShareLink.Expired)]
    [TestCase(ShareLinkStatus.Revoked, ErrorCodes.ShareLink.Revoked)]
    public async Task ExecuteAsync_ShouldRejectTerminalLink(ShareLinkStatus status, string errorCode)
    {
        // Arrange
        var harness = new ShareWriteHarness();
        var link = StoredLink(status, policy: new(ExpiresAt: Now, AllowPreview: false));
        harness.Store.Detail = ReadSnapshot(link);

        // Act
        var result = await harness.Update.ExecuteAsync(new(
            harness.Context, link.PublicId, link.Version, TitleChange: new("Revised title")));

        // Assert
        AssertError(result, errorCode);
        harness.AssertNoWrites();
    }

    [Test]
    public async Task ExecuteAsync_ShouldRejectEmptyPatchBeforeOpeningTransaction()
    {
        // Arrange
        var harness = new ShareWriteHarness();
        var link = StoredLink();

        // Act
        var result = await harness.Update.ExecuteAsync(new(harness.Context, link.PublicId, link.Version));

        // Assert
        AssertValidationError(result, ErrorCodes.ShareLink.ChangesRequired, string.Empty);
        Assert.That(harness.Locks, Is.Empty);
        Assert.That(harness.Store.DetailReads, Is.Empty);
        Assert.That(harness.Transaction.RollbackCount, Is.Zero);
        harness.AssertNoWrites();
    }
}
