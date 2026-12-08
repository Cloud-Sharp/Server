using CloudSharp.Core.Abstractions.Persistence.Tags;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Memberships;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.UseCases.Tags.Listings;
using FluentResults;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using static CloudSharp.Core.Tests.UseCases.Folders.FolderTestData;
using static CloudSharp.Core.Tests.UseCases.Tags.TagTestData;

namespace CloudSharp.Core.Tests.UseCases.Tags.Listings;

[TestFixture]
public class ListTagsUseCaseTests
{
    [TestCase(SpaceStatus.Active)]
    [TestCase(SpaceStatus.Archived)]
    public async Task ExecuteAsync_ShouldUseDefaultPagingAndProjectTags(SpaceStatus spaceStatus)
    {
        // Arrange
        var context = AuthorizeSpace(SpacePermission.SpaceView, spaceStatus);
        var tag = StoredTag(autoTagKey: "magika:image", createdByUserId: null);
        var reader = new RecordingPageReader { Page = new TagReadPage([tag], null) };
        var useCase = new ListTagsUseCase(reader);

        // Act
        var result = await useCase.ExecuteAsync(new ListTagsQuery(context));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value.Items, Is.EqualTo(new[] { TagDtoFor(tag) }));
        Assert.That(result.Value.NextCursor, Is.Null);
        Assert.That(reader.Reads.Single(), Is.EqualTo((context.SpaceId, (string?)null, 50, TagListSort.CreatedAt, true)));
    }

    [TestCase(TagListSort.Name, false, 1)]
    [TestCase(TagListSort.Name, true, 100)]
    [TestCase(TagListSort.CreatedAt, false, 100)]
    [TestCase(TagListSort.CreatedAt, true, 100)]
    public async Task ExecuteAsync_ShouldPreserveReaderOrderAndCursor(TagListSort sort, bool descending, int limit)
    {
        // Arrange
        var context = AuthorizeSpace(SpacePermission.SpaceView);
        var firstById = StoredTag(TagId - 1, name: "Zebra");
        var secondById = StoredTag(name: "Alpha");
        var ascending = sort == TagListSort.CreatedAt ? new[] { firstById, secondById } : [secondById, firstById];
        var pageItems = (descending ? ascending.Reverse() : ascending).Take(limit).ToArray();
        var nextCursor = ascending.Length > limit ? "next-position" : null;
        var reader = new RecordingPageReader { Page = new TagReadPage(pageItems, nextCursor) };
        var useCase = new ListTagsUseCase(reader);
        var query = new ListTagsQuery(context, "current-position", limit, sort, descending);

        // Act
        var result = await useCase.ExecuteAsync(query);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value.Items, Is.EqualTo(pageItems.Select(TagDtoFor)));
        Assert.That(result.Value.NextCursor, Is.EqualTo(nextCursor));
        Assert.That(reader.Reads.Single(), Is.EqualTo((context.SpaceId, query.Cursor, limit, sort, descending)));
    }

    [TestCase(ErrorCodes.Common.DependencyUnavailable)]
    [TestCase(ErrorCodes.Common.CursorInvalid)]
    public async Task ExecuteAsync_ShouldPropagatePageReadFailure(string errorCode)
    {
        // Arrange
        var failure = ReadError(errorCode);
        var useCase = new ListTagsUseCase(new RecordingPageReader { Failure = failure });
        var query = new ListTagsQuery(AuthorizeSpace(SpacePermission.SpaceView), "current-position");

        // Act
        var result = await useCase.ExecuteAsync(query);

        // Assert
        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors.Single(), Is.SameAs(failure));
    }

    [TestCaseSource(nameof(InvalidQueries))]
    public async Task ExecuteAsync_ShouldRejectInvalidInputBeforeReading(ListTagsQuery query, string code, string property)
    {
        // Arrange
        var reader = new RecordingPageReader();
        var useCase = new ListTagsUseCase(reader);

        // Act
        var result = await useCase.ExecuteAsync(query);

        // Assert
        AssertValidationError(result, code, property);
        Assert.That(reader.Reads, Is.Empty);
    }

    private static IEnumerable<TestCaseData> InvalidQueries()
    {
        var query = new ListTagsQuery(AuthorizeSpace(SpacePermission.SpaceView));
        yield return new TestCaseData(query with { Space = null! },
            ErrorCodes.Space.AuthorizationContextRequired, nameof(ListTagsQuery.Space)).SetName("{m}(missing Space context)");
        yield return new TestCaseData(query with { Limit = 0 },
            ErrorCodes.Tag.ListLimitInvalid, nameof(ListTagsQuery.Limit)).SetName("{m}(limit below minimum)");
        yield return new TestCaseData(query with { Limit = 101 },
            ErrorCodes.Tag.ListLimitInvalid, nameof(ListTagsQuery.Limit)).SetName("{m}(limit above maximum)");
        yield return new TestCaseData(query with { Sort = (TagListSort)0 },
            ErrorCodes.Tag.ListSortInvalid, nameof(ListTagsQuery.Sort)).SetName("{m}(unsupported sort)");
        yield return new TestCaseData(query with { Cursor = " " },
            ErrorCodes.Common.CursorInvalid, nameof(ListTagsQuery.Cursor)).SetName("{m}(blank cursor)");
    }

    private sealed class RecordingPageReader : ITagListReader
    {
        public TagReadPage Page { get; init; } = new([], null);
        public IError? Failure { get; init; }
        public List<(long SpaceId, string? Cursor, int Limit, TagListSort Sort, bool Descending)> Reads { get; } = [];

        public Task<Result<TagReadPage>> ReadPageAsync(
            long spaceId,
            string? cursor,
            int limit,
            TagListSort sort,
            bool descending,
            CancellationToken cancellationToken = default)
        {
            Reads.Add((spaceId, cursor, limit, sort, descending));
            return Task.FromResult(Failure is { } failure ? Result.Fail<TagReadPage>(failure) : Result.Ok(Page));
        }
    }
}
