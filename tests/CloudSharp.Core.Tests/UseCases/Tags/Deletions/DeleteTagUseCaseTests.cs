using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.Domain.Tags;
using CloudSharp.Core.UseCases.Tags.Deletions;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using static CloudSharp.Core.Tests.UseCases.Folders.FolderTestData;
using static CloudSharp.Core.Tests.UseCases.Tags.TagTestData;

namespace CloudSharp.Core.Tests.UseCases.Tags.Deletions;

[TestFixture]
public class DeleteTagUseCaseTests
{
    [Test]
    public async Task ExecuteAsync_ShouldDeleteTagAndRemoveItsLinksAtomically()
    {
        // Arrange
        var harness = new TagWriteTestHarness();
        var stored = StoredTag(autoTagKey: "magika:image");
        harness.Tags.Seed(stored);
        var command = new DeleteTagCommand(harness.Context, stored.PublicId, stored.Version);
        var useCase = CreateUseCase(harness);

        // Act
        var result = await useCase.ExecuteAsync(command);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        var read = harness.Tags.UpdateReads.Single();
        Assert.That(read.SpaceId, Is.EqualTo(command.Space.SpaceId));
        Assert.That(read.PublicIds, Is.EqualTo(new[] { stored.PublicId }));
        var (deleted, expectedVersion) = harness.Tags.Updates.Single();
        Assert.That(expectedVersion, Is.EqualTo(stored.Version));
        Assert.That(deleted.Id, Is.EqualTo(stored.Id));
        Assert.That(deleted.Status, Is.EqualTo(TagStatus.Deleted));
        Assert.That(deleted.DeletedAt, Is.EqualTo(Now));
        Assert.That(deleted.UpdatedAt, Is.EqualTo(Now));
        Assert.That(deleted.Version, Is.EqualTo(stored.Version + 1));
        Assert.That(deleted.AutoTagKey, Is.EqualTo(stored.AutoTagKey));
        Assert.That(harness.Links.TagRemovals.Single(), Is.EqualTo((stored.Id, Now)));
        Assert.That(harness.Links.Reads, Is.Empty);
        Assert.That(harness.WritesAtSave, Is.EqualTo(new[] { (0, 1, 1, 0) }));
        harness.AssertCommitted();
    }

    [TestCase(null, TagStatus.Active)]
    [TestCase(SpaceId, TagStatus.Deleted)]
    [TestCase(SpaceId + 1, TagStatus.Active)]
    public async Task ExecuteAsync_ShouldMaskUnavailableTag(long? storedSpaceId, TagStatus tagStatus)
    {
        // Arrange
        var harness = new TagWriteTestHarness();
        if (storedSpaceId is { } spaceId)
        {
            harness.Tags.Seed(StoredTag(spaceId: spaceId, status: tagStatus));
        }

        var command = new DeleteTagCommand(harness.Context, TagPublicId, 5);
        var useCase = CreateUseCase(harness);

        // Act
        var result = await useCase.ExecuteAsync(command);

        // Assert
        AssertError(result, ErrorCodes.Common.ResourceNotFound);
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [Test]
    public async Task ExecuteAsync_ShouldRejectStaleVersionBeforeRemovingLinks()
    {
        // Arrange
        var harness = new TagWriteTestHarness();
        var tag = StoredTag();
        harness.Tags.Seed(tag);
        var command = new DeleteTagCommand(harness.Context, tag.PublicId, tag.Version - 1);
        var useCase = CreateUseCase(harness);

        // Act
        var result = await useCase.ExecuteAsync(command);

        // Assert
        AssertError(result, ErrorCodes.Common.PreconditionFailed);
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [Test]
    public async Task ExecuteAsync_ShouldRejectUnavailableLatestSpaceBeforeTagLock()
    {
        // Arrange
        var harness = new TagWriteTestHarness(SpaceStatus.Deleting);
        var tag = StoredTag();
        harness.Tags.Seed(tag);
        var useCase = CreateUseCase(harness);

        // Act
        var result = await useCase.ExecuteAsync(new DeleteTagCommand(harness.Context, tag.PublicId, tag.Version));

        // Assert
        AssertError(result, ErrorCodes.Common.ResourceNotFound);
        Assert.That(harness.Tags.UpdateReads, Is.Empty);
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [Test]
    public async Task ExecuteAsync_ShouldRollbackLinkRemovalFailureWithoutSaving()
    {
        // Arrange
        var harness = new TagWriteTestHarness();
        var tag = StoredTag();
        harness.Tags.Seed(tag);
        var failure = CommonError.DependencyUnavailable();
        harness.Links.RemoveByTagFailure = failure;
        var useCase = CreateUseCase(harness);

        // Act
        var result = await useCase.ExecuteAsync(new DeleteTagCommand(harness.Context, tag.PublicId, tag.Version));

        // Assert
        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors.Single(), Is.SameAs(failure));
        Assert.That(harness.Links.TagRemovals.Single(), Is.EqualTo((tag.Id, Now)));
        Assert.That(harness.UnitOfWork.SaveChangesCallCount, Is.Zero);
        harness.AssertRolledBack();
    }

    [Test]
    public async Task ExecuteAsync_ShouldRollbackDeleteOnSaveConcurrencyConflict()
    {
        // Arrange
        var harness = new TagWriteTestHarness();
        var tag = StoredTag();
        harness.Tags.Seed(tag);
        harness.UnitOfWork.SaveChangesFailureFactory = _ => CommonError.PreconditionFailed();
        var useCase = CreateUseCase(harness);

        // Act
        var result = await useCase.ExecuteAsync(new DeleteTagCommand(harness.Context, tag.PublicId, tag.Version));

        // Assert
        AssertError(result, ErrorCodes.Common.PreconditionFailed);
        Assert.That(harness.Tags.Updates.Single().ExpectedVersion, Is.EqualTo(tag.Version));
        Assert.That(harness.WritesAtSave, Is.EqualTo(new[] { (0, 1, 1, 0) }));
        harness.AssertRolledBack();
    }

    [TestCaseSource(nameof(InvalidCommands))]
    public async Task ExecuteAsync_ShouldRejectInvalidInputBeforeTransaction(DeleteTagCommand command, string code, string property)
    {
        // Arrange
        var harness = new TagWriteTestHarness();
        var useCase = CreateUseCase(harness);

        // Act
        var result = await useCase.ExecuteAsync(command);

        // Assert
        AssertValidationError(result, code, property);
        harness.AssertNoDependenciesCalled();
    }

    private static IEnumerable<TestCaseData> InvalidCommands()
    {
        var command = new DeleteTagCommand(AuthorizeSpace(), TagPublicId, 5);
        yield return new TestCaseData(command with { Space = null! }, ErrorCodes.Space.AuthorizationContextRequired,
            nameof(DeleteTagCommand.Space)).SetName("{m}(missing Space context)");
        yield return new TestCaseData(command with { TagPublicId = Guid.Empty }, ErrorCodes.Tag.PublicIdInvalid,
            nameof(DeleteTagCommand.TagPublicId)).SetName("{m}(empty tag PublicId)");
        yield return new TestCaseData(command with { ExpectedVersion = -1 }, ErrorCodes.Tag.ExpectedVersionInvalid,
            nameof(DeleteTagCommand.ExpectedVersion)).SetName("{m}(negative expected version)");
    }

    private static DeleteTagUseCase CreateUseCase(TagWriteTestHarness harness) =>
        new(harness.Spaces, harness.Tags, harness.Tags, harness.Links, harness.UnitOfWork, harness.Transaction, harness.Clock);
}
