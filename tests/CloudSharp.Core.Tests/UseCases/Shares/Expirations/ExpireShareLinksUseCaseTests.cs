using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.ShareLinks;
using CloudSharp.Core.UseCases.Shares.Expirations;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using static CloudSharp.Core.Tests.UseCases.Shares.ShareTestData;

namespace CloudSharp.Core.Tests.UseCases.Shares.Expirations;

[TestFixture]
public sealed class ExpireShareLinksUseCaseTests
{
    [TestCase(ShareLinkStatus.Active)]
    [TestCase(ShareLinkStatus.Disabled)]
    public async Task ExecuteAsync_ShouldPersistExpiredStateAtExpiryBoundary(ShareLinkStatus status)
    {
        // Arrange
        var harness = new ShareWriteHarness();
        var link = StoredLink(status, policy: new(ExpiresAt: Now));
        harness.Store.DueLinks = [link];

        // Act
        var result = await harness.Expire.ExecuteAsync(new(12));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value, Is.EqualTo(1));
        Assert.That(harness.Store.DueReads, Is.EqualTo(new[] { (Now, 12) }));
        var update = harness.Store.Updates.Single();
        Assert.That(update.ExpectedVersion, Is.EqualTo(link.Version));
        Assert.That(update.Link.Status, Is.EqualTo(ShareLinkStatus.Expired));
        Assert.That(update.Link.ExpiresAt, Is.EqualTo(link.ExpiresAt));
        Assert.That(update.Link.UpdatedAt, Is.EqualTo(Now));
        Assert.That(update.Link.Version, Is.EqualTo(link.Version + 1));
        Assert.That(harness.Store.Events, Is.EqualTo(new[] { (ShareLinkEventKind.ShareLinkExpired, link.PublicId) }));
        Assert.That(harness.WritesAtSave, Is.EqualTo(new[] { (0, 1, 1) }));
        harness.AssertCommitted();
    }

    [Test]
    public async Task ExecuteAsync_ShouldSkipConcurrentChangeAndContinueBatch()
    {
        // Arrange
        var harness = new ShareWriteHarness();
        var conflicting = StoredLink(policy: new(ExpiresAt: Now.AddMinutes(-10)));
        var next = StoredLink(policy: new(ExpiresAt: Now), id: 502);
        harness.Store.DueLinks = [conflicting, next];
        harness.UnitOfWork.SaveChangesFailureFactory = save => save == 1 ? CommonError.PreconditionFailed() : null;

        // Act
        var result = await harness.Expire.ExecuteAsync(new(2));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value, Is.EqualTo(1));
        Assert.That(harness.Store.Updates.Select(update => (update.Link.PublicId, update.ExpectedVersion)),
            Is.EqualTo(new[] { (conflicting.PublicId, conflicting.Version), (next.PublicId, next.Version) }));
        Assert.That(harness.UnitOfWork.SaveChangesCallCount, Is.EqualTo(2));
        Assert.That(harness.Transaction.RollbackCount, Is.EqualTo(1));
        Assert.That(harness.Transaction.CommitCount, Is.EqualTo(1));
    }

    [Test]
    public async Task ExecuteAsync_ShouldStopBatchOnDependencyFailure()
    {
        // Arrange
        var harness = new ShareWriteHarness();
        var failing = StoredLink(policy: new(ExpiresAt: Now.AddMinutes(-10)));
        var next = StoredLink(policy: new(ExpiresAt: Now), id: 502);
        harness.Store.DueLinks = [failing, next];
        harness.UnitOfWork.SaveChangesFailureFactory = save => save == 1 ? CommonError.DependencyUnavailable() : null;

        // Act
        var result = await harness.Expire.ExecuteAsync(new(2));

        // Assert
        AssertError(result, ErrorCodes.Common.DependencyUnavailable);
        Assert.That(harness.Store.Updates.Select(update => update.Link.PublicId), Is.EqualTo(new[] { failing.PublicId }));
        Assert.That(harness.UnitOfWork.SaveChangesCallCount, Is.EqualTo(1));
        Assert.That(harness.Transaction.RollbackCount, Is.EqualTo(1));
        Assert.That(harness.Transaction.CommitCount, Is.Zero);
    }

    [TestCase(0)]
    [TestCase(-1)]
    public async Task ExecuteAsync_ShouldRejectInvalidBatchBeforeReading(int batchSize)
    {
        // Arrange
        var harness = new ShareWriteHarness();

        // Act
        var result = await harness.Expire.ExecuteAsync(new(batchSize));

        // Assert
        AssertValidationError(result, ErrorCodes.ShareLink.BatchSizeInvalid, nameof(ExpireShareLinksCommand.BatchSize));
        Assert.That(harness.Store.DueReads, Is.Empty);
        harness.AssertNoWrites();
    }
}
