using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Memberships;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.Domain.Tags;
using CloudSharp.Core.UseCases.Tags.Details;
using CloudSharp.Core.UseCases.Tags.Dtos;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using static CloudSharp.Core.Tests.UseCases.Folders.FolderTestData;
using static CloudSharp.Core.Tests.UseCases.Tags.TagTestData;

namespace CloudSharp.Core.Tests.UseCases.Tags.Details;

[TestFixture]
public class GetTagUseCaseTests
{
    [TestCase(SpaceStatus.Active)]
    [TestCase(SpaceStatus.Archived)]
    public async Task ExecuteAsync_ShouldReturnScopedTagWithStoredVersion(SpaceStatus spaceStatus)
    {
        // Arrange
        var context = AuthorizeSpace(SpacePermission.SpaceView, spaceStatus);
        var tag = StoredTag(version: 19, autoTagKey: "magika:code", createdByUserId: null);
        var reader = new RecordingTagStore();
        reader.Seed(tag);
        var useCase = new GetTagUseCase(reader);

        // Act
        var result = await useCase.ExecuteAsync(new GetTagQuery(context, tag.PublicId));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value, Is.EqualTo(new TagResultDto(TagDtoFor(tag), tag.Version)));
        Assert.That(reader.Reads.Single(), Is.EqualTo((context.SpaceId, tag.PublicId)));
    }

    [TestCase(null, TagStatus.Active)]
    [TestCase(SpaceId, TagStatus.Deleted)]
    [TestCase(SpaceId + 1, TagStatus.Active)]
    public async Task ExecuteAsync_ShouldReturnResourceNotFound(long? storedSpaceId, TagStatus tagStatus)
    {
        // Arrange
        var reader = new RecordingTagStore();
        if (storedSpaceId is { } spaceId)
        {
            reader.Seed(StoredTag(spaceId: spaceId, status: tagStatus));
        }

        var useCase = new GetTagUseCase(reader);
        var query = new GetTagQuery(AuthorizeSpace(SpacePermission.SpaceView), TagPublicId);

        // Act
        var result = await useCase.ExecuteAsync(query);

        // Assert
        AssertError(result, ErrorCodes.Common.ResourceNotFound);
        Assert.That(reader.Reads.Single(), Is.EqualTo((query.Space.SpaceId, query.TagPublicId)));
    }

    [Test]
    public async Task ExecuteAsync_ShouldPropagateReaderFailure()
    {
        // Arrange
        var failure = CommonError.DependencyUnavailable();
        var useCase = new GetTagUseCase(new RecordingTagStore { ReadFailure = failure });
        var query = new GetTagQuery(AuthorizeSpace(SpacePermission.SpaceView), TagPublicId);

        // Act
        var result = await useCase.ExecuteAsync(query);

        // Assert
        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors.Single(), Is.SameAs(failure));
    }

    [TestCaseSource(nameof(InvalidQueries))]
    public async Task ExecuteAsync_ShouldRejectInvalidInputBeforeReading(GetTagQuery query, string code, string property)
    {
        // Arrange
        var reader = new RecordingTagStore();
        var useCase = new GetTagUseCase(reader);

        // Act
        var result = await useCase.ExecuteAsync(query);

        // Assert
        AssertValidationError(result, code, property);
        Assert.That(reader.Reads, Is.Empty);
    }

    private static IEnumerable<TestCaseData> InvalidQueries()
    {
        var query = new GetTagQuery(AuthorizeSpace(SpacePermission.SpaceView), TagPublicId);
        yield return new TestCaseData(query with { Space = null! }, ErrorCodes.Space.AuthorizationContextRequired,
            nameof(GetTagQuery.Space)).SetName("{m}(missing Space context)");
        yield return new TestCaseData(query with { TagPublicId = Guid.Parse("00000000-0000-7000-c000-000000000001") },
            ErrorCodes.Tag.PublicIdInvalid, nameof(GetTagQuery.TagPublicId)).SetName("{m}(UUIDv7 with invalid variant)");
    }
}
