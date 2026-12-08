using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.ShareLinks;
using CloudSharp.Core.Domain.Spaces;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using static CloudSharp.Core.Tests.UseCases.Shares.ShareTestData;
using FolderData = CloudSharp.Core.Tests.UseCases.Folders.FolderTestData;

namespace CloudSharp.Core.Tests.UseCases.Shares.Activations;

[TestFixture]
public sealed class ActivateShareLinkUseCaseTests
{
    [Test]
    public async Task ExecuteAsync_ShouldActivateLinkWithTrashedTarget()
    {
        // Arrange
        var harness = new ShareWriteHarness();
        var context = harness.Context;
        var link = StoredLink(ShareLinkStatus.Disabled);
        harness.Store.Detail = ReadSnapshot(link, ContentLifecycleStatus.Trashed);

        // Act
        var result = await harness.Activate.ExecuteAsync(new(context, link.PublicId, link.Version));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        var update = harness.Store.Updates.Single();
        Assert.That(update.ExpectedVersion, Is.EqualTo(link.Version));
        Assert.That(update.Link.Status, Is.EqualTo(ShareLinkStatus.Active));
        Assert.That(update.Link.DisabledAt, Is.Null);
        Assert.That(result.Value.Version, Is.EqualTo(link.Version + 1));
        Assert.That(result.Value.ShareLink.Status, Is.EqualTo(ShareLinkStatus.Active));
        Assert.That(harness.Store.Events, Is.EqualTo(new[] { (ShareLinkEventKind.ShareLinkActivated, link.PublicId) }));
        Assert.That(harness.Locks, Is.EqualTo(new[] { (context.MountId, ContentTreeLockMode.Shared) }));
        Assert.That(harness.WritesAtSave, Is.EqualTo(new[] { (0, 1, 1) }));
        harness.AssertCommitted();
    }

    [Test]
    public async Task ExecuteAsync_ShouldPreserveVersionForUnchangedState()
    {
        // Arrange
        var harness = new ShareWriteHarness();
        var link = StoredLink(ShareLinkStatus.Active);
        harness.Store.Detail = ReadSnapshot(link);

        // Act
        var result = await harness.Activate.ExecuteAsync(new(harness.Context, link.PublicId, link.Version));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value.Version, Is.EqualTo(link.Version));
        Assert.That(result.Value.ShareLink.UpdatedAt, Is.EqualTo(link.UpdatedAt));
        harness.AssertNoWrites();
    }

    [Test]
    public async Task ExecuteAsync_ShouldRejectStaleVersionBeforeUnchangedStateCanSucceed()
    {
        // Arrange
        var harness = new ShareWriteHarness();
        var link = StoredLink(ShareLinkStatus.Active);
        harness.Store.Detail = ReadSnapshot(link);

        // Act
        var result = await harness.Activate.ExecuteAsync(new(harness.Context, link.PublicId, link.Version - 1));

        // Assert
        AssertError(result, ErrorCodes.Common.PreconditionFailed);
        harness.AssertNoWrites();
    }

    [TestCase(ShareLinkStatus.Disabled, ErrorCodes.ShareLink.Expired)]
    [TestCase(ShareLinkStatus.Revoked, ErrorCodes.ShareLink.Revoked)]
    public async Task ExecuteAsync_ShouldRejectTerminalLink(ShareLinkStatus status, string errorCode)
    {
        // Arrange
        var harness = new ShareWriteHarness();
        var link = StoredLink(status, policy: new(ExpiresAt: Now, AllowPreview: false));
        harness.Store.Detail = ReadSnapshot(link);

        // Act
        var result = await harness.Activate.ExecuteAsync(new(harness.Context, link.PublicId, link.Version));

        // Assert
        AssertError(result, errorCode);
        harness.AssertNoWrites();
    }

    [Test]
    public async Task ExecuteAsync_ShouldRejectActivationAbovePermissions()
    {
        // Arrange
        var harness = new ShareWriteHarness(canDownload: false);
        var link = StoredLink(ShareLinkStatus.Disabled);
        harness.Store.Detail = ReadSnapshot(link);

        // Act
        var result = await harness.Activate.ExecuteAsync(new(harness.Context, link.PublicId, link.Version));

        // Assert
        AssertError(result, ErrorCodes.Auth.SpacePermissionDenied);
        harness.AssertNoWrites();
    }

    [TestCase(SpaceStatus.Archived, MountStatus.Active, ErrorCodes.Space.Archived)]
    [TestCase(SpaceStatus.Active, MountStatus.Archived, ErrorCodes.Mount.Archived)]
    public async Task ExecuteAsync_ShouldRejectLatestArchivedScope(
        SpaceStatus latestSpaceStatus, MountStatus latestMountStatus, string errorCode)
    {
        // Arrange
        var harness = new ShareWriteHarness(latestSpaceStatus) { LatestMountStatus = latestMountStatus };
        var link = StoredLink(ShareLinkStatus.Disabled);
        harness.Store.Detail = ReadSnapshot(link);

        // Act
        var result = await harness.Activate.ExecuteAsync(new(harness.Context, link.PublicId, link.Version));

        // Assert
        AssertError(result, errorCode);
        Assert.That(harness.Locks, Is.EqualTo(new[] { (harness.Context.MountId, ContentTreeLockMode.Shared) }));
        Assert.That(harness.Store.DetailReads, Is.Empty);
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ExecuteAsync_ShouldReturnResourceNotFound(bool otherMount)
    {
        // Arrange
        var harness = new ShareWriteHarness();
        var link = StoredLink(ShareLinkStatus.Disabled, target: ShareLinkTarget.Folder(SpaceId, FolderData.MountId + 1, 101));
        harness.Store.Detail = otherMount ? ReadSnapshot(link) : null;

        // Act
        var result = await harness.Activate.ExecuteAsync(new(harness.Context, link.PublicId, link.Version));

        // Assert
        AssertError(result, ErrorCodes.Common.ResourceNotFound);
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }
}
