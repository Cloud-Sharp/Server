using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.ShareLinks;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.UseCases.Shares.Listings;
using CloudSharp.TestSupport.Fakes;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using static CloudSharp.Core.Tests.UseCases.Shares.ShareTestData;

namespace CloudSharp.Core.Tests.UseCases.Shares.Listings;

[TestFixture]
public sealed class ListShareLinksUseCaseTests
{
    [Test]
    public async Task ExecuteAsync_ShouldReturnDefaultPageInArchivedMount()
    {
        // Arrange
        var context = Authorize(spaceStatus: SpaceStatus.Archived, mountStatus: MountStatus.Archived);
        var disabled = StoredLink(ShareLinkStatus.Disabled);
        var store = new RecordingShareLinkStore { Page = new([ReadSnapshot(disabled)], "next-position") };
        var useCase = new ListShareLinksUseCase(store, new FakeClock(Now));

        // Act
        var result = await useCase.ExecuteAsync(new(context));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        var criteria = store.PageReads.Single();
        Assert.That(criteria.MountId, Is.EqualTo(context.MountId));
        Assert.That(criteria.Now, Is.EqualTo(Now));
        Assert.That(criteria.Statuses, Is.EquivalentTo(new[] { ShareLinkStatus.Active, ShareLinkStatus.Disabled }));
        Assert.That(criteria.TargetPublicId, Is.Null);
        Assert.That(criteria.CreatedByUserId, Is.Null);
        Assert.That(criteria.Cursor, Is.Null);
        Assert.That(criteria.Limit, Is.EqualTo(50));
        Assert.That(criteria.Descending, Is.True);
        var item = result.Value.Items.Single();
        Assert.That(item.ShareLinkPublicId, Is.EqualTo(disabled.PublicId));
        Assert.That(item.Status, Is.EqualTo(ShareLinkStatus.Disabled));
        Assert.That(item.CreatedBy.UserPublicId, Is.EqualTo(User(disabled.CreatedByUserId).PublicId));
        Assert.That(result.Value.NextCursor, Is.EqualTo("next-position"));
    }

    [Test]
    public async Task ExecuteAsync_ShouldProjectEffectiveStatusAndForwardExplicitFilters()
    {
        // Arrange
        var context = Authorize();
        var elapsed = StoredLink(policy: new(ExpiresAt: Now));
        var store = new RecordingShareLinkStore { Page = new([ReadSnapshot(elapsed)], null) };
        var useCase = new ListShareLinksUseCase(store, new FakeClock(Now));
        var query = new ListShareLinksQuery(
            context, "position", 7, [ShareLinkStatus.Expired], SharedFolderPublicId, CreatedByMe: true, Descending: false);

        // Act
        var result = await useCase.ExecuteAsync(query);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        var criteria = store.PageReads.Single();
        Assert.That(criteria.Statuses, Is.EqualTo(new[] { ShareLinkStatus.Expired }));
        Assert.That(criteria.TargetPublicId, Is.EqualTo(SharedFolderPublicId));
        Assert.That(criteria.CreatedByUserId, Is.EqualTo(context.Space.UserId));
        Assert.That(criteria.Cursor, Is.EqualTo(query.Cursor));
        Assert.That(criteria.Limit, Is.EqualTo(query.Limit));
        Assert.That(criteria.Descending, Is.False);
        Assert.That(result.Value.Items.Single().Status, Is.EqualTo(ShareLinkStatus.Expired));
        Assert.That(result.Value.NextCursor, Is.Null);
    }

    [TestCase(0)]
    [TestCase(101)]
    public async Task ExecuteAsync_ShouldRejectInvalidLimitBeforeReading(int limit)
    {
        // Arrange
        var store = new RecordingShareLinkStore();
        var useCase = new ListShareLinksUseCase(store, new FakeClock(Now));

        // Act
        var result = await useCase.ExecuteAsync(new(Authorize(), Limit: limit));

        // Assert
        AssertValidationError(result, ErrorCodes.Content.ListLimitInvalid, nameof(ListShareLinksQuery.Limit));
        Assert.That(store.PageReads, Is.Empty);
    }
}
