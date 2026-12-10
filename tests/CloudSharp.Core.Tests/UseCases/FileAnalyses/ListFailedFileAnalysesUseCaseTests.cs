using CloudSharp.Core.Abstractions.Persistence.FileAnalyses;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.UseCases.FileAnalyses.FailedListings;
using FluentResults;
using NUnit.Framework;

namespace CloudSharp.Core.Tests.UseCases.FileAnalyses;

public sealed class ListFailedFileAnalysesUseCaseTests
{
    [TestCase(TestName ="FA-05-NULL ExecuteAsync_ShouldThrowArgumentNullException")]
    public void ExecuteAsync_ShouldThrowArgumentNullException()
    {
        var harness = new FileAnalysisTestHarness();

        Assert.ThrowsAsync<ArgumentNullException>(async () => await harness.ListFailed.ExecuteAsync(null!));

        harness.AssertNoDependencyCalls();
    }

    [TestCaseSource(nameof(InvalidQueries))]
    public async Task ExecuteAsync_ShouldReturnValidationError(
        ListFailedFileAnalysesQuery query,
        string errorCode,
        string propertyName)
    {
        var harness = new FileAnalysisTestHarness();

        var result = await harness.ListFailed.ExecuteAsync(query);

        FileAnalysisTestData.Failure(result, errorCode, propertyName);
        harness.AssertNoDependencyCalls();
    }

    [TestCaseSource(nameof(DefaultPageScopes))]
    public async Task ExecuteAsync_ShouldReturnScopedLatestFailurePage(
        SpaceStatus spaceStatus,
        MountStatus mountStatus)
    {
        var harness = new FileAnalysisTestHarness();
        var items = new[]
        {
            FileAnalysisTestData.FailedItem(),
            FileAnalysisTestData.FailedItem(
                analysisPublicId: PublicId(610_002), type: FileAnalysisType.MalwareScan,
                status: FileAnalysisStatus.Partial, errorCode: FileAnalysisTestData.ScanIncomplete,
                attempt: 2, sequence: 5, fileName: "Photo.jpg"),
        };
        harness.MountPages.Enqueue(Result.Ok(new FailedFileAnalysisReadPage(items, "p1")));
        var mount = FileAnalysisTestData.MountContext(spaceStatus, mountStatus);

        var result = await harness.ListFailed.ExecuteAsync(new ListFailedFileAnalysesQuery(mount));

        var dto = FileAnalysisTestData.Success(result);
        Assert.That(dto.Items, Is.EqualTo(items.Select(FileAnalysisTestData.Dto).ToArray()));
        Assert.That(dto.NextCursor, Is.EqualTo("p1"));
        Assert.That(harness.MountPageReads, Is.EqualTo(new[] { (mount.MountId, (FileAnalysisType?)null, (string?)null, 50) }));
        Assert.That(harness.AdminPageReads, Is.Empty);
        harness.AssertNoWrites();
        Assert.That(harness.Transaction.TransactionIds, Is.Empty);
    }

    [TestCase(TestName ="FA-05-03 ExecuteAsync_ShouldForwardFiltersAndCursorWithoutReordering")]
    public async Task ExecuteAsync_ShouldForwardFiltersAndCursorWithoutReordering()
    {
        var harness = new FileAnalysisTestHarness();
        var firstItems = new[] { FileAnalysisTestData.FailedItem(type: FileAnalysisType.Metadata) };
        var secondItems = new[]
        {
            FileAnalysisTestData.FailedItem(analysisPublicId: PublicId(610_010), sequence: 10),
            FileAnalysisTestData.FailedItem(analysisPublicId: PublicId(610_009), sequence: 9),
        };
        harness.MountPages.Enqueue(Result.Ok(new FailedFileAnalysisReadPage(firstItems, "p1")));
        harness.MountPages.Enqueue(Result.Ok(new FailedFileAnalysisReadPage(secondItems, null)));
        var mount = FileAnalysisTestData.MountContext();

        var first = await harness.ListFailed.ExecuteAsync(
            new ListFailedFileAnalysesQuery(mount, FileAnalysisType.Metadata, Limit: 1));
        var firstDto = FileAnalysisTestData.Success(first);
        var second = await harness.ListFailed.ExecuteAsync(
            new ListFailedFileAnalysesQuery(mount, FileAnalysisType.Metadata, firstDto.NextCursor, 100));

        var secondDto = FileAnalysisTestData.Success(second);
        Assert.That(firstDto.Items, Is.EqualTo(firstItems.Select(FileAnalysisTestData.Dto).ToArray()));
        Assert.That(firstDto.NextCursor, Is.EqualTo("p1"));
        Assert.That(secondDto.Items, Is.EqualTo(secondItems.Select(FileAnalysisTestData.Dto).ToArray()));
        Assert.That(secondDto.NextCursor, Is.Null);
        Assert.That(harness.MountPageReads, Is.EqualTo(new[]
        {
            (mount.MountId, (FileAnalysisType?)FileAnalysisType.Metadata, (string?)null, 1),
            (mount.MountId, (FileAnalysisType?)FileAnalysisType.Metadata, (string?)"p1", 100),
        }));
        harness.AssertNoWrites();
    }

    [TestCase(TestName ="FA-05-04 ExecuteAsync_ShouldReturnEmptyPage")]
    public async Task ExecuteAsync_ShouldReturnEmptyPage()
    {
        var harness = new FileAnalysisTestHarness();
        harness.MountPages.Enqueue(Result.Ok(new FailedFileAnalysisReadPage([], null)));
        var mount = FileAnalysisTestData.MountContext();

        var result = await harness.ListFailed.ExecuteAsync(
            new ListFailedFileAnalysesQuery(mount, FileAnalysisType.Thumbnail, "valid-cursor", 25));

        var dto = FileAnalysisTestData.Success(result);
        Assert.That(dto.Items, Is.Empty);
        Assert.That(dto.NextCursor, Is.Null);
        Assert.That(harness.MountPageReads, Has.Count.EqualTo(1));
        Assert.That(harness.AdminPageReads, Is.Empty);
        harness.AssertNoWrites();
    }

    [TestCaseSource(nameof(ReaderErrors))]
    public async Task ExecuteAsync_ShouldPropagateReaderFailure(string errorCode)
    {
        var harness = new FileAnalysisTestHarness();
        harness.EnqueueMountPageFailure(errorCode);
        var mount = FileAnalysisTestData.MountContext();

        var result = await harness.ListFailed.ExecuteAsync(
            new ListFailedFileAnalysesQuery(mount, Cursor: "invalid-at-store"));

        FileAnalysisTestData.Failure(result, errorCode);
        Assert.That(harness.MountPageReads, Has.Count.EqualTo(1));
        harness.AssertNoWrites();
        Assert.That(harness.Transaction.TransactionIds, Is.Empty);
    }

    [TestCase(TestName ="FA-05-06 ExecuteAsync_ShouldNotRereadSpaceOrMountState")]
    public async Task ExecuteAsync_ShouldNotRereadSpaceOrMountState()
    {
        var harness = new FileAnalysisTestHarness();
        harness.MountPages.Enqueue(Result.Ok(new FailedFileAnalysisReadPage([], null)));
        var mount = FileAnalysisTestData.MountContext(SpaceStatus.Active);

        var result = await harness.ListFailed.ExecuteAsync(new ListFailedFileAnalysesQuery(mount));

        var dto = FileAnalysisTestData.Success(result);
        Assert.That(dto.Items, Is.Empty);
        Assert.That(harness.FileReads, Is.Empty);
        Assert.That(harness.ScopedFileReads, Is.Empty);
        Assert.That(harness.AdminFileReads, Is.Empty);
        Assert.That(harness.Calls, Is.EqualTo(new[] { "failed-list.read-mount" }));
        Assert.That(harness.Transaction.TransactionIds, Is.Empty);
        harness.AssertNoWrites();
    }

    private static IEnumerable<TestCaseData> InvalidQueries()
    {
        var mount = FileAnalysisTestData.MountContext();
        yield return new TestCaseData(new ListFailedFileAnalysesQuery(null!),
                ErrorCodes.Mount.AuthorizationContextRequired, nameof(ListFailedFileAnalysesQuery.Mount))
            .SetName("FA-05-01 ExecuteAsync_ShouldReturnValidationErrorForMissingMount");
        yield return new TestCaseData(new ListFailedFileAnalysesQuery(mount, (FileAnalysisType)999),
                ErrorCodes.Content.ListTypeInvalid, nameof(ListFailedFileAnalysesQuery.AnalysisType))
            .SetName("FA-05-01 ExecuteAsync_ShouldReturnValidationErrorForAnalysisType");
        foreach (var cursor in new[] { "", " " })
        {
            yield return new TestCaseData(new ListFailedFileAnalysesQuery(mount, Cursor: cursor),
                    ErrorCodes.Common.CursorInvalid, nameof(ListFailedFileAnalysesQuery.Cursor))
                .SetName($"FA-05-01 ExecuteAsync_ShouldReturnValidationErrorForCursor_{cursor.Length}");
        }

        foreach (var limit in new[] { 0, 101 })
        {
            yield return new TestCaseData(new ListFailedFileAnalysesQuery(mount, Limit: limit),
                    ErrorCodes.Content.ListLimitInvalid, nameof(ListFailedFileAnalysesQuery.Limit))
                .SetName($"FA-05-01 ExecuteAsync_ShouldReturnValidationErrorForLimit_{limit}");
        }
    }

    private static IEnumerable<TestCaseData> DefaultPageScopes()
    {
        yield return new TestCaseData(SpaceStatus.Active, MountStatus.Active)
            .SetName("FA-05-02 ExecuteAsync_ShouldReturnScopedLatestFailurePageForActiveScope");
        yield return new TestCaseData(SpaceStatus.Archived, MountStatus.Archived)
            .SetName("FA-05-02 ExecuteAsync_ShouldReturnScopedLatestFailurePageForArchivedScope");
    }

    private static IEnumerable<TestCaseData> ReaderErrors()
    {
        yield return new TestCaseData(ErrorCodes.Common.CursorInvalid)
            .SetName("FA-05-05 ExecuteAsync_ShouldPropagateCursorInvalid");
        yield return new TestCaseData(ErrorCodes.Common.DependencyUnavailable)
            .SetName("FA-05-05 ExecuteAsync_ShouldPropagateDependencyUnavailable");
    }

    private static Guid PublicId(long value) =>
        global::CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots.PublicId(value);
}
