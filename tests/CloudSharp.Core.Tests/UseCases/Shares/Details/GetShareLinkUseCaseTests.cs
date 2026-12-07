using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.ShareLinks;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.UseCases.Shares.Details;
using CloudSharp.Core.UseCases.Shares.Dtos;
using CloudSharp.TestSupport.Fakes;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using static CloudSharp.Core.Tests.UseCases.Shares.ShareTestData;
using FolderData = CloudSharp.Core.Tests.UseCases.Folders.FolderTestData;

namespace CloudSharp.Core.Tests.UseCases.Shares.Details;

[TestFixture]
public sealed class GetShareLinkUseCaseTests
{
    [Test]
    public async Task ExecuteAsync_ShouldProjectManagementFields()
    {
        // Arrange
        var link = StoredLink(
            policy: new("Review", Now.AddDays(2), AllowPreview: false, AllowDownload: true, MaxDownloadCount: 5),
            passwordHash: "existing-password-hash", completedCount: 2);
        var snapshot = ReadSnapshot(link);
        var store = new RecordingShareLinkStore { Detail = snapshot };
        var useCase = new GetShareLinkUseCase(store, new FakeClock(Now));

        // Act
        var result = await useCase.ExecuteAsync(new(Authorize(), link.PublicId));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value.ShareLink, Is.EqualTo(new ShareLinkDto(
            link.PublicId,
            "Review",
            new ShareLinkTargetDto(
                ShareLinkTargetType.Folder, snapshot.Target.PublicId, snapshot.Target.Name, ContentLifecycleStatus.Active),
            ShareLinkStatus.Active,
            true,
            false,
            true,
            Now.AddDays(2),
            5,
            2,
            new ShareLinkCreatorDto(snapshot.CreatedByPublicId, snapshot.CreatedByDisplayName),
            link.LastAccessedAt,
            link.CreatedAt,
            link.UpdatedAt)));
    }

    [Test]
    public async Task ExecuteAsync_ShouldReturnEffectiveStatusAndObservedVersion()
    {
        // Arrange
        var context = Authorize(spaceStatus: SpaceStatus.Archived);
        var link = StoredLink(policy: new(ExpiresAt: Now), completedCount: 3);
        var store = new RecordingShareLinkStore { Detail = ReadSnapshot(link, ContentLifecycleStatus.Trashed) };
        var useCase = new GetShareLinkUseCase(store, new FakeClock(Now));

        // Act
        var result = await useCase.ExecuteAsync(new(context, link.PublicId));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(store.DetailReads, Is.EqualTo(new[] { (context.MountId, link.PublicId) }));
        Assert.That(result.Value.Version, Is.EqualTo(link.Version));
        Assert.That(result.Value.ShareLink.ShareLinkPublicId, Is.EqualTo(link.PublicId));
        Assert.That(result.Value.ShareLink.Status, Is.EqualTo(ShareLinkStatus.Expired));
        Assert.That(result.Value.ShareLink.Target.LifecycleStatus, Is.EqualTo(ContentLifecycleStatus.Trashed));
        Assert.That(result.Value.ShareLink.CompletedDownloadCount, Is.EqualTo(3L));
        Assert.That(result.Value.ShareLink.LastAccessedAt, Is.EqualTo(link.LastAccessedAt));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ExecuteAsync_ShouldReturnResourceNotFound(bool otherMount)
    {
        // Arrange
        var link = StoredLink(target: ShareLinkTarget.Folder(SpaceId, FolderData.MountId + 1, 101));
        var context = Authorize();
        var store = new RecordingShareLinkStore { Detail = otherMount ? ReadSnapshot(link) : null };
        var useCase = new GetShareLinkUseCase(store, new FakeClock(Now));

        // Act
        var result = await useCase.ExecuteAsync(new(context, link.PublicId));

        // Assert
        AssertError(result, ErrorCodes.Common.ResourceNotFound);
        Assert.That(store.DetailReads, Is.EqualTo(new[] { (context.MountId, link.PublicId) }));
    }
}
