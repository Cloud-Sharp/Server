using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.ShareLinks;
using CloudSharp.Core.Domain.Spaces;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using static CloudSharp.Core.Tests.UseCases.Shares.ShareTestData;
using FolderData = CloudSharp.Core.Tests.UseCases.Folders.FolderTestData;

namespace CloudSharp.Core.Tests.UseCases.Shares.Revocations;

[TestFixture]
public sealed class RevokeShareLinkUseCaseTests
{
    [TestCase(ShareLinkStatus.Active)]
    [TestCase(ShareLinkStatus.Disabled)]
    public async Task ExecuteAsync_ShouldRevokeLinkInArchivedScope(ShareLinkStatus status)
    {
        // Arrange
        var context = Authorize(
            canDownload: false, spaceStatus: SpaceStatus.Archived, mountStatus: MountStatus.Archived);
        var harness = new ShareWriteHarness(SpaceStatus.Archived) { LatestMountStatus = MountStatus.Archived };
        var link = StoredLink(status);
        harness.Store.Detail = ReadSnapshot(link);

        // Act
        var result = await harness.Revoke.ExecuteAsync(new(context, link.PublicId, link.Version));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        var update = harness.Store.Updates.Single();
        Assert.That(update.ExpectedVersion, Is.EqualTo(link.Version));
        Assert.That(update.Link.Status, Is.EqualTo(ShareLinkStatus.Revoked));
        Assert.That(update.Link.RevokedAt, Is.EqualTo(Now));
        Assert.That(result.Value.Version, Is.EqualTo(link.Version + 1));
        Assert.That(harness.Store.Events, Is.EqualTo(new[] { (ShareLinkEventKind.ShareLinkRevoked, link.PublicId) }));
        Assert.That(harness.Locks, Is.Empty);
        Assert.That(harness.UnitOfWork.SaveChangesCallCount, Is.EqualTo(1));
        harness.AssertCommitted();
    }

    [TestCase(ShareLinkStatus.Active)]
    [TestCase(ShareLinkStatus.Revoked)]
    public async Task ExecuteAsync_ShouldReturnCurrentVersionForEndedLinkDespiteStaleVersion(ShareLinkStatus status)
    {
        // Arrange
        var harness = new ShareWriteHarness();
        var link = StoredLink(status, policy: new(ExpiresAt: Now, AllowPreview: false));
        harness.Store.Detail = ReadSnapshot(link);

        // Act
        var result = await harness.Revoke.ExecuteAsync(new(harness.Context, link.PublicId, link.Version - 1));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value.Version, Is.EqualTo(link.Version));
        harness.AssertNoWrites();
    }

    [Test]
    public async Task ExecuteAsync_ShouldRejectStaleVersionForLiveLink()
    {
        // Arrange
        var harness = new ShareWriteHarness();
        var link = StoredLink();
        harness.Store.Detail = ReadSnapshot(link);

        // Act
        var result = await harness.Revoke.ExecuteAsync(new(harness.Context, link.PublicId, link.Version - 1));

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

        // Act
        var result = await harness.Revoke.ExecuteAsync(new(harness.Context, link.PublicId, link.Version));

        // Assert
        AssertError(result, ErrorCodes.Common.ResourceNotFound);
        Assert.That(harness.Store.DetailReads, Is.EqualTo(new[] { (harness.Context.MountId, link.PublicId) }));
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }
}
