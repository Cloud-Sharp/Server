using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.ShareLinks;
using CloudSharp.Core.Domain.Spaces;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using static CloudSharp.Core.Tests.UseCases.Shares.ShareTestData;
using FolderData = CloudSharp.Core.Tests.UseCases.Folders.FolderTestData;

namespace CloudSharp.Core.Tests.UseCases.Shares.Disables;

[TestFixture]
public sealed class DisableShareLinkUseCaseTests
{
    [Test]
    public async Task ExecuteAsync_ShouldDisableLinkInArchivedScope()
    {
        // Arrange
        var context = Authorize(
            canDownload: false, spaceStatus: SpaceStatus.Archived, mountStatus: MountStatus.Archived);
        var harness = new ShareWriteHarness(SpaceStatus.Archived) { LatestMountStatus = MountStatus.Archived };
        var link = StoredLink(ShareLinkStatus.Active);
        harness.Store.Detail = ReadSnapshot(link);

        // Act
        var result = await harness.Disable.ExecuteAsync(new(context, link.PublicId, link.Version));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        var update = harness.Store.Updates.Single();
        Assert.That(update.ExpectedVersion, Is.EqualTo(link.Version));
        Assert.That(update.Link.Status, Is.EqualTo(ShareLinkStatus.Disabled));
        Assert.That(update.Link.DisabledAt, Is.EqualTo(Now));
        Assert.That(result.Value.Version, Is.EqualTo(link.Version + 1));
        Assert.That(result.Value.ShareLink.Status, Is.EqualTo(ShareLinkStatus.Disabled));
        Assert.That(harness.Store.Events, Is.EqualTo(new[] { (ShareLinkEventKind.ShareLinkDisabled, link.PublicId) }));
        Assert.That(harness.Locks, Is.Empty);
        Assert.That(harness.WritesAtSave, Is.EqualTo(new[] { (0, 1, 1) }));
        harness.AssertCommitted();
    }

    [Test]
    public async Task ExecuteAsync_ShouldPreserveVersionForUnchangedState()
    {
        // Arrange
        var harness = new ShareWriteHarness();
        var link = StoredLink(ShareLinkStatus.Disabled);
        harness.Store.Detail = ReadSnapshot(link);

        // Act
        var result = await harness.Disable.ExecuteAsync(new(harness.Context, link.PublicId, link.Version));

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
        var link = StoredLink(ShareLinkStatus.Disabled);
        harness.Store.Detail = ReadSnapshot(link);

        // Act
        var result = await harness.Disable.ExecuteAsync(new(harness.Context, link.PublicId, link.Version - 1));

        // Assert
        AssertError(result, ErrorCodes.Common.PreconditionFailed);
        harness.AssertNoWrites();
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
        var result = await harness.Disable.ExecuteAsync(new(harness.Context, link.PublicId, link.Version));

        // Assert
        AssertError(result, errorCode);
        harness.AssertNoWrites();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ExecuteAsync_ShouldReturnResourceNotFound(bool otherMount)
    {
        // Arrange
        var harness = new ShareWriteHarness();
        var link = StoredLink(target: ShareLinkTarget.Folder(SpaceId, FolderData.MountId + 1, 101));
        harness.Store.Detail = otherMount ? ReadSnapshot(link) : null;

        // Act
        var result = await harness.Disable.ExecuteAsync(new(harness.Context, link.PublicId, link.Version));

        // Assert
        AssertError(result, ErrorCodes.Common.ResourceNotFound);
        Assert.That(harness.Store.DetailReads, Is.EqualTo(new[] { (harness.Context.MountId, link.PublicId) }));
        harness.AssertNoWrites();
    }
}
