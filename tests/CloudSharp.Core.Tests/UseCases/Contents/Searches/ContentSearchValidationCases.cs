using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.UseCases.Contents;
using CloudSharp.Core.UseCases.Contents.Searches;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;

namespace CloudSharp.Core.Tests.UseCases.Contents.Searches;

internal static class ContentSearchValidationCases
{
    public static IEnumerable<TestCaseData> InvalidQueries()
    {
        var valid = new ContentSearchCriteria("report", []);
        var tagOnly = new ContentSearchCriteria(null, [PublicId(901)]);

        yield return Invalid("missing criteria", null,
            ErrorCodes.Content.SearchCriteriaRequired, "Criteria");
        yield return Invalid("neither text nor tags", new ContentSearchCriteria(null, []),
            ErrorCodes.Content.SearchConditionRequired, "Criteria.Text");
        yield return Invalid("whitespace text with a tag", tagOnly with { Text = " \t " },
            ErrorCodes.Content.SearchTextLengthInvalid, "Criteria.Text");
        yield return Invalid("201 characters after trimming", valid with { Text = $" {new string('x', 201)} " },
            ErrorCodes.Content.SearchTextLengthInvalid, "Criteria.Text");
        yield return Invalid("11 whitespace-separated terms",
            valid with { Text = string.Join('\u2003', Enumerable.Repeat("term", 11)) },
            ErrorCodes.Content.SearchTermCountInvalid, "Criteria.Text");
        yield return Invalid("11 distinct tags",
            tagOnly with { TagPublicIds = Enumerable.Range(901, 11).Select(id => PublicId(id)).ToArray() },
            ErrorCodes.Content.SearchTagCountInvalid, "Criteria.TagPublicIds");
        yield return Invalid("tag ID is not an RFC-variant UUIDv7",
            tagOnly with { TagPublicIds = [Guid.Parse("00000000-0000-7000-0000-000000000901")] },
            ErrorCodes.Content.SearchTagPublicIdInvalid, "Criteria.TagPublicIds[0]");
        yield return Invalid("missing tag list", valid with { TagPublicIds = null! },
            ErrorCodes.Content.SearchTagPublicIdsRequired, "Criteria.TagPublicIds");
        yield return Invalid("unknown entry type", valid with { Type = (ContentEntryTypeFilter)99 },
            ErrorCodes.Content.ListTypeInvalid, "Criteria.Type");
        yield return Invalid("unknown sort", valid with { Sort = (ContentSearchSort)99 },
            ErrorCodes.Content.ListSortInvalid, "Criteria.Sort");
        yield return Invalid("relevance with tags only", tagOnly with { Sort = ContentSearchSort.Relevance },
            ErrorCodes.Content.SearchRelevanceTextRequired, "Criteria.Text");
        yield return Invalid("direction with implicit relevance", valid with { Descending = false },
            ErrorCodes.Content.SearchRelevanceDirectionInvalid, "Criteria.Descending");
        yield return Invalid("direction with explicit relevance",
            valid with { Sort = ContentSearchSort.Relevance, Descending = true },
            ErrorCodes.Content.SearchRelevanceDirectionInvalid, "Criteria.Descending");

        foreach (var status in new[] { ContentLifecycleStatus.Trashed, ContentLifecycleStatus.Purging, ContentLifecycleStatus.Purged })
        {
            yield return Invalid($"lifecycle status {status}", valid with { LifecycleStatus = status },
                ErrorCodes.Content.SearchLifecycleStatusInvalid, "Criteria.LifecycleStatus");
        }

        yield return Invalid("blank cursor", valid, ErrorCodes.Common.CursorInvalid, "Cursor", cursor: " ");
        yield return Invalid("limit 0", valid, ErrorCodes.Content.ListLimitInvalid, "Limit", limit: 0);
        yield return Invalid("limit 101", valid, ErrorCodes.Content.ListLimitInvalid, "Limit", limit: 101);
    }

    private static TestCaseData Invalid(
        string name,
        ContentSearchCriteria? criteria,
        string errorCode,
        string propertyName,
        string? cursor = null,
        int limit = 50) =>
        new TestCaseData(criteria, cursor, limit, errorCode, propertyName).SetName($"{{m}}({name})");
}
