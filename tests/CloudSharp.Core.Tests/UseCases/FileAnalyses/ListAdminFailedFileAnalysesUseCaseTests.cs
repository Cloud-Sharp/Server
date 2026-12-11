using CloudSharp.Core.Abstractions.Persistence.FileAnalyses;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.UseCases.FileAnalyses.AdminListings;
using FluentResults;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;

namespace CloudSharp.Core.Tests.UseCases.FileAnalyses;

public sealed class ListAdminFailedFileAnalysesUseCaseTests
{
    [TestCase(TestName ="FA-07-NULL ExecuteAsync_ShouldThrowArgumentNullException")]
    public void ExecuteAsync_ShouldThrowArgumentNullException()
    {
        var harness = new FileAnalysisTestHarness();

        Assert.ThrowsAsync<ArgumentNullException>(async () => await harness.ListAdminFailed.ExecuteAsync(null!));

        harness.AssertNoDependencyCalls();
    }

    [TestCaseSource(nameof(InvalidQueries))]
    public async Task ExecuteAsync_ShouldReturnValidationError(
        ListAdminFailedFileAnalysesQuery query,
        string errorCode,
        string propertyName)
    {
        var harness = new FileAnalysisTestHarness();

        var result = await harness.ListAdminFailed.ExecuteAsync(query);

        FileAnalysisTestData.Failure(result, errorCode, propertyName);
        harness.AssertNoDependencyCalls();
    }

    [TestCase(TestName ="FA-07-02 ExecuteAsync_ShouldMapAdminFailurePage")]
    public async Task ExecuteAsync_ShouldMapAdminFailurePage()
    {
        var harness = new FileAnalysisTestHarness();
        var items = new[]
        {
            FileAnalysisTestData.AdminItem(),
            FileAnalysisTestData.AdminItem(
                FileAnalysisTestData.FailedItem(
                    analysisPublicId: PublicId(610_002), type: FileAnalysisType.Thumbnail,
                    status: FileAnalysisStatus.Partial, errorCode: FileAnalysisTestData.ScanIncomplete,
                    fileName: "Trashed.bin"),
                spacePublicId: PublicId(202), mountPublicId: PublicId(300_072),
                provider: null, modelVersion: null),
        };
        harness.AdminPages.Enqueue(Result.Ok(new AdminFailedFileAnalysisReadPage(items, "p1")));

        var result = await harness.ListAdminFailed.ExecuteAsync(
            new ListAdminFailedFileAnalysesQuery(FileAnalysisTestData.Admin()));

        var dto = FileAnalysisTestData.Success(result);
        Assert.That(dto.Items, Is.EqualTo(items.Select(FileAnalysisTestData.Dto).ToArray()));
        Assert.That(dto.NextCursor, Is.EqualTo("p1"));
        Assert.That(harness.AdminPageReads, Is.EqualTo(new[] { ((FileAnalysisType?)null, (string?)null, 50) }));
        Assert.That(harness.MountPageReads, Is.Empty);
        harness.AssertNoWrites();
        Assert.That(harness.Transaction.TransactionIds, Is.Empty);
    }

    [TestCase(TestName ="FA-07-03 ExecuteAsync_ShouldForwardFilterLimitAndCursorWithoutReordering")]
    public async Task ExecuteAsync_ShouldForwardFilterLimitAndCursorWithoutReordering()
    {
        var harness = new FileAnalysisTestHarness();
        var firstItems = new[] { FileAnalysisTestData.AdminItem() };
        var secondItems = new[]
        {
            FileAnalysisTestData.AdminItem(
                FileAnalysisTestData.FailedItem(analysisPublicId: PublicId(610_010)),
                spacePublicId: PublicId(201)),
            FileAnalysisTestData.AdminItem(
                FileAnalysisTestData.FailedItem(analysisPublicId: PublicId(610_009)),
                spacePublicId: PublicId(202)),
        };
        harness.AdminPages.Enqueue(Result.Ok(new AdminFailedFileAnalysisReadPage(firstItems, "p1")));
        harness.AdminPages.Enqueue(Result.Ok(new AdminFailedFileAnalysisReadPage(secondItems, null)));
        var admin = FileAnalysisTestData.Admin();

        var first = await harness.ListAdminFailed.ExecuteAsync(
            new ListAdminFailedFileAnalysesQuery(admin, FileAnalysisType.Metadata, Limit: 1));
        var firstDto = FileAnalysisTestData.Success(first);
        var second = await harness.ListAdminFailed.ExecuteAsync(
            new ListAdminFailedFileAnalysesQuery(admin, FileAnalysisType.Metadata, firstDto.NextCursor, 100));

        var secondDto = FileAnalysisTestData.Success(second);
        Assert.That(firstDto.Items, Is.EqualTo(firstItems.Select(FileAnalysisTestData.Dto).ToArray()));
        Assert.That(firstDto.NextCursor, Is.EqualTo("p1"));
        Assert.That(secondDto.Items, Is.EqualTo(secondItems.Select(FileAnalysisTestData.Dto).ToArray()));
        Assert.That(secondDto.NextCursor, Is.Null);
        Assert.That(harness.AdminPageReads, Is.EqualTo(new[]
        {
            ((FileAnalysisType?)FileAnalysisType.Metadata, (string?)null, 1),
            ((FileAnalysisType?)FileAnalysisType.Metadata, (string?)"p1", 100),
        }));
        harness.AssertNoWrites();
    }

    [TestCase(TestName ="FA-07-04 ExecuteAsync_ShouldReturnEmptyAdminPage")]
    public async Task ExecuteAsync_ShouldReturnEmptyAdminPage()
    {
        var harness = new FileAnalysisTestHarness();
        harness.AdminPages.Enqueue(Result.Ok(new AdminFailedFileAnalysisReadPage([], null)));

        var result = await harness.ListAdminFailed.ExecuteAsync(
            new ListAdminFailedFileAnalysesQuery(FileAnalysisTestData.Admin(), FileAnalysisType.MalwareScan));

        var dto = FileAnalysisTestData.Success(result);
        Assert.That(dto.Items, Is.Empty);
        Assert.That(dto.NextCursor, Is.Null);
        Assert.That(harness.AdminPageReads, Has.Count.EqualTo(1));
        Assert.That(harness.MountPageReads, Is.Empty);
        harness.AssertNoWrites();
    }

    [TestCaseSource(nameof(ReaderErrors))]
    public async Task ExecuteAsync_ShouldPropagateReaderFailure(string errorCode)
    {
        var harness = new FileAnalysisTestHarness();
        harness.EnqueueAdminPageFailure(errorCode);

        var result = await harness.ListAdminFailed.ExecuteAsync(
            new ListAdminFailedFileAnalysesQuery(FileAnalysisTestData.Admin(), Cursor: "invalid-at-store"));

        FileAnalysisTestData.Failure(result, errorCode);
        Assert.That(harness.AdminPageReads, Has.Count.EqualTo(1));
        harness.AssertNoWrites();
        Assert.That(harness.Transaction.TransactionIds, Is.Empty);
    }

    private static IEnumerable<TestCaseData> InvalidQueries()
    {
        var admin = FileAnalysisTestData.Admin();
        yield return new TestCaseData(new ListAdminFailedFileAnalysesQuery(null!),
                ErrorCodes.Admin.AuthorizationContextRequired, nameof(ListAdminFailedFileAnalysesQuery.Admin))
            .SetName("FA-07-01 ExecuteAsync_ShouldReturnValidationErrorForMissingAdmin");
        yield return new TestCaseData(new ListAdminFailedFileAnalysesQuery(admin, (FileAnalysisType)999),
                ErrorCodes.Content.ListTypeInvalid, nameof(ListAdminFailedFileAnalysesQuery.AnalysisType))
            .SetName("FA-07-01 ExecuteAsync_ShouldReturnValidationErrorForAnalysisType");
        foreach (var cursor in new[] { "", " " })
        {
            yield return new TestCaseData(new ListAdminFailedFileAnalysesQuery(admin, Cursor: cursor),
                    ErrorCodes.Common.CursorInvalid, nameof(ListAdminFailedFileAnalysesQuery.Cursor))
                .SetName($"FA-07-01 ExecuteAsync_ShouldReturnValidationErrorForCursor_{cursor.Length}");
        }

        foreach (var limit in new[] { 0, 101 })
        {
            yield return new TestCaseData(new ListAdminFailedFileAnalysesQuery(admin, Limit: limit),
                    ErrorCodes.Content.ListLimitInvalid, nameof(ListAdminFailedFileAnalysesQuery.Limit))
                .SetName($"FA-07-01 ExecuteAsync_ShouldReturnValidationErrorForLimit_{limit}");
        }
    }

    private static IEnumerable<TestCaseData> ReaderErrors()
    {
        yield return new TestCaseData(ErrorCodes.Common.CursorInvalid)
            .SetName("FA-07-05 ExecuteAsync_ShouldPropagateCursorInvalid");
        yield return new TestCaseData(ErrorCodes.Common.DependencyUnavailable)
            .SetName("FA-07-05 ExecuteAsync_ShouldPropagateDependencyUnavailable");
    }
}
