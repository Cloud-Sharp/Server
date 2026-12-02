using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.Domain.Tags;
using CloudSharp.Core.UseCases.Tags.Dtos;
using CloudSharp.Core.UseCases.Tags.Merges;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using static CloudSharp.Core.Tests.UseCases.Folders.FolderTestData;
using static CloudSharp.Core.Tests.UseCases.Tags.TagTestData;

namespace CloudSharp.Core.Tests.UseCases.Tags.Merges;

[TestFixture]
public class MergeTagsUseCaseTests
{
    [TestCase(2)]
    [TestCase(20)]
    public async Task ExecuteAsync_ShouldMergeLinksAndTransferFirstSourceKeyWithoutChangingTargetVersion(int sourceCount)
    {
        // Arrange
        var harness = new TagWriteTestHarness();
        var target = StoredTag(version: 13);
        var first = StoredTag(TagId + 1, name: "Image", autoTagKey: "magika:image", version: 2);
        var second = StoredTag(TagId + 2, name: "Document", autoTagKey: "magika:document", version: 7);
        var otherSources = Enumerable.Range(3, sourceCount - 2)
            .Select(i => StoredTag(TagId + i, name: $"Source {i}"));
        Tag[] sources = [first, second, ..otherSources];
        var requestedIds = sources.Reverse().Select(tag => tag.PublicId).ToArray();
        harness.Tags.Seed([target, ..sources.Reverse()]);
        var command = new MergeTagsCommand(harness.Context, target.PublicId, target.Version, requestedIds);
        var useCase = CreateUseCase(harness);

        // Act
        var result = await useCase.ExecuteAsync(command);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value, Is.EqualTo(new TagResultDto(TagDtoFor(target), target.Version)));
        var read = harness.Tags.UpdateReads.Single();
        Assert.That(read.SpaceId, Is.EqualTo(command.Space.SpaceId));
        Assert.That(read.PublicIds, Is.EquivalentTo(requestedIds.Append(target.PublicId)));
        Assert.That(harness.Links.Merges, Is.EqualTo(sources.Select(source => (source.Id, target.Id, Now))));
        Assert.That(harness.Links.Reads, Is.Empty);

        AssertMergedSource(harness, first, expectedKey: null);
        foreach (var source in sources.Skip(1))
        {
            AssertMergedSource(harness, source, expectedKey: source.AutoTagKey);
        }

        var (updatedTarget, expectedVersion) = harness.Tags.Updates.Single(write => write.Tag.Id == target.Id);
        Assert.That(updatedTarget.AutoTagKey, Is.EqualTo(first.AutoTagKey));
        Assert.That(TagDtoFor(updatedTarget), Is.EqualTo(TagDtoFor(target)));
        Assert.That(updatedTarget.Version, Is.EqualTo(target.Version));
        Assert.That(expectedVersion, Is.EqualTo(target.Version));
        Assert.That(harness.WritesAtSave.Last(), Is.EqualTo((0, sourceCount + 1, 0, sourceCount)));
        harness.AssertCommitted();
    }

    [Test]
    public async Task ExecuteAsync_ShouldPreserveOccupiedTargetKey()
    {
        // Arrange
        var harness = new TagWriteTestHarness();
        var target = StoredTag(autoTagKey: "magika:document");
        var source = StoredTag(TagId + 1, name: "Image", autoTagKey: "magika:image");
        harness.Tags.Seed(target, source);
        var useCase = CreateUseCase(harness);

        // Act
        var result = await useCase.ExecuteAsync(new MergeTagsCommand(harness.Context, target.PublicId, target.Version, [source.PublicId]));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value, Is.EqualTo(new TagResultDto(TagDtoFor(target), target.Version)));
        AssertMergedSource(harness, source, expectedKey: source.AutoTagKey);
        Assert.That(harness.Tags.Updates.Select(write => write.Tag.Id), Is.EqualTo(new[] { source.Id }));
        Assert.That(harness.WritesAtSave, Is.EqualTo(new[] { (0, 1, 0, 1) }));
        harness.AssertCommitted();
    }

    [TestCase(null, TagStatus.Active)]
    [TestCase(SpaceId, TagStatus.Deleted)]
    [TestCase(SpaceId + 1, TagStatus.Active)]
    public async Task ExecuteAsync_ShouldMaskUnavailableSourceBeforeMovingAnyLinks(long? sourceSpaceId, TagStatus sourceStatus)
    {
        // Arrange
        var harness = new TagWriteTestHarness();
        var target = StoredTag();
        var validSource = StoredTag(TagId + 1, name: "Document");
        var rejectedSourceId = PublicId(710_000 + TagId + 2);
        harness.Tags.Seed(target, validSource);
        if (sourceSpaceId is { } spaceId)
        {
            harness.Tags.Seed(StoredTag(TagId + 2, spaceId: spaceId, name: "Image", status: sourceStatus));
        }

        var command = new MergeTagsCommand(harness.Context, target.PublicId, target.Version, [validSource.PublicId, rejectedSourceId]);
        var useCase = CreateUseCase(harness);

        // Act
        var result = await useCase.ExecuteAsync(command);

        // Assert
        AssertError(result, ErrorCodes.Common.ResourceNotFound);
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [Test]
    public async Task ExecuteAsync_ShouldMaskDeletedTargetBeforeVersionCheck()
    {
        // Arrange
        var harness = new TagWriteTestHarness();
        var target = StoredTag(status: TagStatus.Deleted);
        var source = StoredTag(TagId + 1, name: "Document");
        harness.Tags.Seed(target, source);
        var command = new MergeTagsCommand(harness.Context, target.PublicId, target.Version - 1, [source.PublicId]);
        var useCase = CreateUseCase(harness);

        // Act
        var result = await useCase.ExecuteAsync(command);

        // Assert
        AssertError(result, ErrorCodes.Common.ResourceNotFound);
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [Test]
    public async Task ExecuteAsync_ShouldCheckTargetVersionBeforeRejectingMissingSource()
    {
        // Arrange
        var harness = new TagWriteTestHarness();
        var target = StoredTag();
        harness.Tags.Seed(target);
        var command = new MergeTagsCommand(harness.Context, target.PublicId, target.Version - 1, [PublicId(77_000)]);
        var useCase = CreateUseCase(harness);

        // Act
        var result = await useCase.ExecuteAsync(command);

        // Assert
        AssertError(result, ErrorCodes.Common.PreconditionFailed);
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [Test]
    public async Task ExecuteAsync_ShouldRejectArchivedLatestSpaceBeforeTagLocks()
    {
        // Arrange
        var harness = new TagWriteTestHarness(SpaceStatus.Archived);
        var command = new MergeTagsCommand(harness.Context, TagPublicId, 5, [PublicId(77_000)]);
        var useCase = CreateUseCase(harness);

        // Act
        var result = await useCase.ExecuteAsync(command);

        // Assert
        AssertError(result, ErrorCodes.Space.Archived);
        Assert.That(harness.Tags.UpdateReads, Is.Empty);
        harness.AssertNoWrites();
        harness.AssertRolledBack();
    }

    [Test]
    public async Task ExecuteAsync_ShouldStopRemainingMovesAndRollbackAfterLinkFailure()
    {
        // Arrange
        var harness = new TagWriteTestHarness();
        var target = StoredTag();
        var first = StoredTag(TagId + 1, name: "Image");
        var second = StoredTag(TagId + 2, name: "Document");
        var last = StoredTag(TagId + 3, name: "Audio");
        harness.Tags.Seed(target, first, second, last);
        var failure = CommonError.DependencyUnavailable();
        harness.Links.MergeFailure = sourceId => sourceId == second.Id ? failure : null;
        var command = new MergeTagsCommand(harness.Context, target.PublicId, target.Version,
            [last.PublicId, second.PublicId, first.PublicId]);
        var useCase = CreateUseCase(harness);

        // Act
        var result = await useCase.ExecuteAsync(command);

        // Assert
        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors.Single(), Is.SameAs(failure));
        Assert.That(harness.Links.Merges, Is.EqualTo(new[] { (first.Id, target.Id, Now), (second.Id, target.Id, Now) }));
        Assert.That(harness.UnitOfWork.SaveChangesCallCount, Is.Zero);
        harness.AssertRolledBack();
    }

    [Test]
    public async Task ExecuteAsync_ShouldRollbackAfterSaveConcurrencyConflict()
    {
        // Arrange
        var harness = new TagWriteTestHarness();
        var target = StoredTag();
        var source = StoredTag(TagId + 1, name: "Image");
        harness.Tags.Seed(target, source);
        harness.UnitOfWork.SaveChangesFailureFactory = _ => CommonError.PreconditionFailed();
        var useCase = CreateUseCase(harness);

        // Act
        var result = await useCase.ExecuteAsync(new MergeTagsCommand(harness.Context, target.PublicId, target.Version, [source.PublicId]));

        // Assert
        AssertError(result, ErrorCodes.Common.PreconditionFailed);
        Assert.That(harness.Tags.Updates.Single().ExpectedVersion, Is.EqualTo(source.Version));
        Assert.That(harness.WritesAtSave, Is.EqualTo(new[] { (0, 1, 0, 1) }));
        harness.AssertRolledBack();
    }

    [TestCaseSource(nameof(InvalidCommands))]
    public async Task ExecuteAsync_ShouldRejectInvalidInputBeforeTransaction(MergeTagsCommand command, string code, string property)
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
        var source = PublicId(77_000);
        var command = new MergeTagsCommand(AuthorizeSpace(), TagPublicId, 5, [source]);
        yield return new TestCaseData(command with { Space = null! }, ErrorCodes.Space.AuthorizationContextRequired,
            nameof(MergeTagsCommand.Space)).SetName("{m}(missing Space context)");
        yield return new TestCaseData(command with { TargetTagPublicId = Guid.Empty }, ErrorCodes.Tag.PublicIdInvalid,
            nameof(MergeTagsCommand.TargetTagPublicId)).SetName("{m}(invalid target UUID)");
        yield return new TestCaseData(command with { ExpectedVersion = 0 }, ErrorCodes.Tag.ExpectedVersionInvalid,
            nameof(MergeTagsCommand.ExpectedVersion)).SetName("{m}(zero target version)");
        yield return new TestCaseData(command with { SourceTagPublicIds = null! }, ErrorCodes.Tag.SourceTagPublicIdsInvalid,
            nameof(MergeTagsCommand.SourceTagPublicIds)).SetName("{m}(missing source list)");
        yield return new TestCaseData(command with { SourceTagPublicIds = [] }, ErrorCodes.Tag.SourceTagPublicIdsInvalid,
            nameof(MergeTagsCommand.SourceTagPublicIds)).SetName("{m}(empty source list)");
        yield return new TestCaseData(command with { SourceTagPublicIds = [source, source] }, ErrorCodes.Tag.SourceTagPublicIdsInvalid,
            nameof(MergeTagsCommand.SourceTagPublicIds)).SetName("{m}(duplicate source)");
        yield return new TestCaseData(command with { SourceTagPublicIds = [source, TagPublicId] }, ErrorCodes.Tag.SourceTagPublicIdsInvalid,
            nameof(MergeTagsCommand.SourceTagPublicIds)).SetName("{m}(target among sources)");
        yield return new TestCaseData(command with { SourceTagPublicIds = Enumerable.Range(1, 21).Select(i => PublicId(77_000 + i)).ToArray() },
            ErrorCodes.Tag.SourceTagPublicIdsInvalid, nameof(MergeTagsCommand.SourceTagPublicIds)).SetName("{m}(too many sources)");
        yield return new TestCaseData(command with { SourceTagPublicIds = [Guid.Empty] }, ErrorCodes.Tag.PublicIdInvalid,
            $"{nameof(MergeTagsCommand.SourceTagPublicIds)}[0]").SetName("{m}(invalid source UUID)");
    }

    private static void AssertMergedSource(TagWriteTestHarness harness, Tag original, string? expectedKey)
    {
        var (source, expectedVersion) = harness.Tags.Updates.Single(write => write.Tag.Id == original.Id);
        Assert.That(expectedVersion, Is.EqualTo(original.Version));
        Assert.That(source.Status, Is.EqualTo(TagStatus.Deleted));
        Assert.That(source.Version, Is.EqualTo(original.Version + 1));
        Assert.That(source.DeletedAt, Is.EqualTo(Now));
        Assert.That(source.UpdatedAt, Is.EqualTo(Now));
        Assert.That(source.AutoTagKey, Is.EqualTo(expectedKey));
    }

    private static MergeTagsUseCase CreateUseCase(TagWriteTestHarness harness) =>
        new(harness.Spaces, harness.Tags, harness.Tags, harness.Links, harness.UnitOfWork, harness.Transaction, harness.Clock);
}
