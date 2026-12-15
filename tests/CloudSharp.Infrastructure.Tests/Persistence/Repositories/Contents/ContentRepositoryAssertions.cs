using CloudSharp.Core.Abstractions.Persistence.Contents;
using FluentResults;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Contents;

/// <summary>Content 페이지 순회와 snapshot 비교를 한 곳에 모은다.</summary>
internal static class ContentRepositoryAssertions
{
    public const int DefaultMaxPages = 500;

    /// <summary>
    /// 직전 페이지의 NextCursor를 그대로 넘겨 끝까지 읽는다. 반복 cursor나 상한 초과는 실패로 본다.
    /// 마지막 페이지의 NextCursor가 null인 것은 루프 종료 조건이므로 반환 전에 보장된다.
    /// </summary>
    public static async Task<IReadOnlyList<ContentEntryReadPage>> CollectPagesAsync(
        Func<string?, Task<Result<ContentEntryReadPage>>> readPage,
        int maxPages = DefaultMaxPages)
    {
        var pages = new List<ContentEntryReadPage>();
        var seenCursors = new HashSet<string>(StringComparer.Ordinal);
        string? cursor = null;
        for (var index = 0; index < maxPages; index++)
        {
            var page = FolderRepositoryAssertions.RequireSuccess(await readPage(cursor));
            pages.Add(page);
            if (page.NextCursor is null)
            {
                return pages;
            }

            Assert.That(
                seenCursors.Add(page.NextCursor),
                Is.True,
                $"Cursor repeated during traversal: {page.NextCursor}");
            cursor = page.NextCursor;
        }

        Assert.Fail($"Page traversal exceeded {maxPages} pages.");
        return pages;
    }

    public static IReadOnlyList<long> Ids(IEnumerable<ContentEntryReadPage> pages) =>
        pages.SelectMany(page => page.Items).Select(item => item.Id).ToArray();

    public static IReadOnlyList<string> Names(IEnumerable<ContentEntryReadPage> pages) =>
        pages.SelectMany(page => page.Items).Select(item => item.Name).ToArray();

    public static void AssertNoDuplicateIds(IEnumerable<ContentEntryReadPage> pages)
    {
        var ids = Ids(pages);
        Assert.That(ids.Distinct().Count(), Is.EqualTo(ids.Count), "Page traversal repeated an item id.");
    }

    public static void AssertSinglePage(ContentEntryReadPage page, IEnumerable<long> expectedIds, params long[] rest)
    {
        Assert.Multiple(() =>
        {
            Assert.That(page.Items.Select(item => item.Id), Is.EqualTo(expectedIds.Concat(rest)));
            Assert.That(page.NextCursor, Is.Null);
        });
    }

    public static void AssertEmpty(ContentEntryReadPage page)
    {
        Assert.Multiple(() =>
        {
            Assert.That(page.Items, Is.Empty);
            Assert.That(page.NextCursor, Is.Null);
        });
    }

    public static void AssertCursorInvalid(ResultBase result, string context)
    {
        Assert.Multiple(() =>
        {
            Assert.That(result.IsFailed, Is.True, context);
            Assert.That(
                result.Errors.Any(error =>
                    error.Metadata.TryGetValue(
                        CloudSharp.Core.Common.Errors.CloudSharpError.ErrorCodeMetadataKey,
                        out var code)
                    && code is string value
                    && value == CloudSharp.Core.Common.Errors.ErrorCodes.Common.CursorInvalid),
                Is.True,
                $"{context}: expected CURSOR_INVALID: {result}");
        });
    }
}
