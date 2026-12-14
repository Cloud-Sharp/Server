using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.UseCases.Files.AdminListings;
using FluentResults;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using static CloudSharp.Core.Tests.UseCases.Files.AdminFileTestData;

namespace CloudSharp.Core.Tests.UseCases.Files.AdminListings;

[TestFixture]
public sealed class ListAdminFilesUseCaseTests
{
    [TestCase(TestName = "FL-06-LIST-NULL ExecuteAsync_ShouldThrowArgumentNullException")]
    public void ExecuteAsync_ShouldThrowArgumentNullException()
    {
        var harness = new AdminFileTestHarness();

        Assert.ThrowsAsync<ArgumentNullException>(async () => await harness.List.ExecuteAsync(null!));

        harness.AssertNoDependencyCalls();
    }

    [TestCaseSource(nameof(InvalidQueries))]
    public async Task ExecuteAsync_ShouldReturnValidationErrorBeforeReading(
        ListAdminFilesQuery query,
        string errorCode,
        string propertyName)
    {
        var harness = new AdminFileTestHarness();

        var result = await harness.List.ExecuteAsync(query);

        Failure(result, errorCode, propertyName);
        harness.AssertNoDependencyCalls();
    }

    [TestCase(TestName = "FL-06-03 ExecuteAsync_ShouldApplyDefaultsAndMapCrossSpacePage")]
    public async Task ExecuteAsync_ShouldApplyDefaultsAndMapCrossSpacePage()
    {
        var harness = new AdminFileTestHarness();
        var createdAt = AdminFileTestData.Now.AddHours(-1);
        var items = new[]
        {
            ListItem(802, spacePublicId: PublicId(8), mountPublicId: PublicId(300_302),
                name: "Active.exe", createdAt: createdAt),
            ListItem(801, spacePublicId: PublicId(7), mountPublicId: PublicId(300_301),
                name: "Trashed.exe", lifecycleStatus: ContentLifecycleStatus.Trashed,
                malwareReleasedAt: ReleasedAt, createdAt: createdAt),
        };
        harness.Files.PageOutcomes.Enqueue(Result.Ok(new AdminFileReadPage(items, null)));

        var result = await harness.List.ExecuteAsync(new ListAdminFilesQuery(Admin()));

        var dto = Success(result);
        Assert.That(dto.Items, Is.EqualTo(items.Select(ListItemDto).ToArray()));
        Assert.That(dto.NextCursor, Is.Null);
        Assert.That(harness.Files.PageReads.Single(), Is.EqualTo(
            (FileScanStatus.Malicious, (bool?)null, (string?)null, 50)));
        harness.AssertNoDetailProjection();
        harness.AssertNoWrites();
        Assert.That(harness.TransactionExecutor.ExecutionCount, Is.Zero);
    }

    [TestCase(TestName = "FL-06-04 ExecuteAsync_ShouldForwardCursorAndLimitAcrossPages")]
    public async Task ExecuteAsync_ShouldForwardCursorAndLimitAcrossPages()
    {
        var harness = new AdminFileTestHarness();
        var firstItems = new[] { ListItem(803) };
        var secondItems = new[] { ListItem(802), ListItem(801) };
        harness.Files.PageOutcomes.Enqueue(Result.Ok(new AdminFileReadPage(firstItems, "p1")));
        harness.Files.PageOutcomes.Enqueue(Result.Ok(new AdminFileReadPage(secondItems, null)));
        var admin = Admin();

        var firstResult = await harness.List.ExecuteAsync(
            new ListAdminFilesQuery(admin, Released: false, Limit: 1));
        var first = Success(firstResult);
        var secondResult = await harness.List.ExecuteAsync(
            new ListAdminFilesQuery(admin, Released: false, Cursor: first.NextCursor, Limit: 100));

        var second = Success(secondResult);
        Assert.That(first.Items, Is.EqualTo(firstItems.Select(ListItemDto).ToArray()));
        Assert.That(first.NextCursor, Is.EqualTo("p1"));
        Assert.That(second.Items, Is.EqualTo(secondItems.Select(ListItemDto).ToArray()));
        Assert.That(second.NextCursor, Is.Null);
        Assert.That(harness.Files.PageReads, Is.EqualTo(new[]
        {
            (FileScanStatus.Malicious, (bool?)false, (string?)null, 1),
            (FileScanStatus.Malicious, (bool?)false, (string?)"p1", 100),
        }));
        harness.AssertNoDetailProjection();
    }

    [TestCase(TestName = "FL-06-05 ExecuteAsync_ShouldReturnReleasedFileWithReleaseTimestamp")]
    public async Task ExecuteAsync_ShouldReturnReleasedFileWithReleaseTimestamp()
    {
        var harness = new AdminFileTestHarness();
        var item = ListItem(malwareReleasedAt: ReleasedAt);
        harness.Files.PageOutcomes.Enqueue(Result.Ok(new AdminFileReadPage([item], null)));

        var result = await harness.List.ExecuteAsync(new ListAdminFilesQuery(Admin(), Released: true));

        var dto = Success(result);
        Assert.That(dto.Items, Is.EqualTo(new[] { ListItemDto(item) }));
        Assert.That(dto.Items.Single().MalwareReleasedAt, Is.EqualTo(ReleasedAt));
        Assert.That(harness.Files.PageReads.Single(), Is.EqualTo(
            (FileScanStatus.Malicious, (bool?)true, (string?)null, 50)));
    }

    [TestCase(FileScanStatus.Pending, TestName = "FL-06-06 ExecuteAsync_ShouldReturnEmptyPageForPending")]
    [TestCase(FileScanStatus.Passed, TestName = "FL-06-06 ExecuteAsync_ShouldReturnEmptyPageForPassed")]
    [TestCase(FileScanStatus.Failed, TestName = "FL-06-06 ExecuteAsync_ShouldReturnEmptyPageForFailed")]
    [TestCase(FileScanStatus.Skipped, TestName = "FL-06-06 ExecuteAsync_ShouldReturnEmptyPageForSkipped")]
    public async Task ExecuteAsync_ShouldReturnEmptyPage(FileScanStatus scanStatus)
    {
        var harness = new AdminFileTestHarness();
        harness.Files.PageOutcomes.Enqueue(Result.Ok(new AdminFileReadPage([], null)));

        var result = await harness.List.ExecuteAsync(new ListAdminFilesQuery(Admin(), scanStatus));

        var dto = Success(result);
        Assert.That(dto.Items, Is.Empty);
        Assert.That(dto.NextCursor, Is.Null);
        Assert.That(harness.Files.PageReads.Single(), Is.EqualTo(
            (scanStatus, (bool?)null, (string?)null, 50)));
        harness.AssertNoDetailProjection();
    }

    [TestCase(ErrorCodes.Common.CursorInvalid, TestName = "FL-06-07 ExecuteAsync_ShouldPropagateCursorFailure")]
    [TestCase(ErrorCodes.Common.DependencyUnavailable, TestName = "FL-06-07 ExecuteAsync_ShouldPropagateReaderFailure")]
    public async Task ExecuteAsync_ShouldPropagateReaderFailure(string errorCode)
    {
        var harness = new AdminFileTestHarness();
        harness.Files.PageOutcomes.Enqueue(Result.Fail<AdminFileReadPage>(Error(errorCode)));

        var result = await harness.List.ExecuteAsync(
            new ListAdminFilesQuery(Admin(), Cursor: "invalid-at-store"));

        Failure(result, errorCode);
        Assert.That(harness.Files.PageReads, Has.Count.EqualTo(1));
        harness.AssertNoDetailProjection();
        harness.AssertNoWrites();
        Assert.That(harness.TransactionExecutor.ExecutionCount, Is.Zero);
    }

    private static IEnumerable<TestCaseData> InvalidQueries()
    {
        var admin = Admin();
        var valid = new ListAdminFilesQuery(admin);
        yield return new TestCaseData(valid with { Admin = null! },
                ErrorCodes.Admin.AuthorizationContextRequired, nameof(ListAdminFilesQuery.Admin))
            .SetName("FL-06-01 ExecuteAsync_ShouldReturnValidationErrorForMissingAdmin");
        yield return new TestCaseData(valid with { ScanStatus = (FileScanStatus)999 },
                ErrorCodes.File.ScanStatusInvalid, nameof(ListAdminFilesQuery.ScanStatus))
            .SetName("FL-06-01 ExecuteAsync_ShouldReturnValidationErrorForScanStatus");
        foreach (var cursor in new[] { "", " " })
        {
            yield return new TestCaseData(valid with { Cursor = cursor },
                    ErrorCodes.Common.CursorInvalid, nameof(ListAdminFilesQuery.Cursor))
                .SetName($"FL-06-02 ExecuteAsync_ShouldReturnValidationErrorForCursor_{cursor.Length}");
        }

        foreach (var limit in new[] { 0, 101 })
        {
            yield return new TestCaseData(valid with { Limit = limit },
                    ErrorCodes.Content.ListLimitInvalid, nameof(ListAdminFilesQuery.Limit))
                .SetName($"FL-06-02 ExecuteAsync_ShouldReturnValidationErrorForLimit_{limit}");
        }
    }
}
