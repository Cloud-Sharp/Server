using CloudSharp.Core.Abstractions.Persistence.FileAnalyses;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Infrastructure.Persistence.Repositories;
using Dapper;
using NUnit.Framework;
using static CloudSharp.Infrastructure.Tests.Persistence.Repositories.FolderRepositoryAssertions;
using static CloudSharp.Infrastructure.Tests.Persistence.Repositories.FolderRepositoryTestDatabase;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.FileAnalyses;

/// <summary>RP-104·105 IFailedFileAnalysisReader의 PostgreSQL 계약이다.</summary>
[TestFixture]
[Category("Integration")]
[NonParallelizable]
public sealed class FailedFileAnalysisReaderIntegrationTests
{
    private const string ProviderFailed = "ANALYSIS_PROVIDER_FAILED";
    private readonly FolderRepositoryTestDatabase database = new("cloudsharp_failed_analysis_reader");

    [OneTimeSetUp]
    public Task StartAsync() => database.StartAsync();

    [SetUp]
    public Task ResetAsync() => database.ResetAsync();

    [OneTimeTearDown]
    public async Task StopAsync() => await database.DisposeAsync();

    [Test]
    [Property("CaseId", "RP-104-DB-01")]
    public async Task ReadMountPageAsync_ShouldReturnOnlyTheAuthorizedMount()
    {
        var file = await database.InsertFileAsync(database.MountId, null, "Report.pdf");
        var failed = await SeedAsync(file, FileAnalysisType.Metadata, sequence: 4, attempt: 3, minutes: 1);
        var partial = await SeedAsync(
            file, FileAnalysisType.MalwareScan, FileAnalysisStatus.Partial, errorCode: "ANALYSIS_SCAN_INCOMPLETE", minutes: 2);
        await SeedAsync(await database.InsertFileAsync(database.OtherMountId, null, "other.pdf"), minutes: 3);
        await SeedAsync(await database.InsertFileAsync(database.ForeignMountId, null, "foreign.pdf"), minutes: 4);
        await using var scope = database.CreateScope();
        using var recorder = new NpgsqlCommandRecorder();

        var page = RequireSuccess(await scope.FailedAnalyses.ReadMountPageAsync(database.MountId, null, null, 50));

        Assert.That(recorder.Queries, Has.Count.EqualTo(1));
        Assert.That(page.NextCursor, Is.Null);
        Assert.That(page.Items, Is.EqualTo(new[]
        {
            new FailedFileAnalysisReadItem(
                partial, FileAnalysisType.MalwareScan, FileAnalysisStatus.Partial, "ANALYSIS_SCAN_INCOMPLETE", 1, 1,
                file.PublicId!.Value, "Report.pdf", CreatedAt, CreatedAt.AddMinutes(2)),
            new FailedFileAnalysisReadItem(
                failed, FileAnalysisType.Metadata, FileAnalysisStatus.Failed, ProviderFailed, 3, 4,
                file.PublicId!.Value, "Report.pdf", CreatedAt, CreatedAt.AddMinutes(1)),
        }));
        Assert.That(scope.Context.ChangeTracker.Entries(), Is.Empty);
        // 실행기 정보는 관리자 목록에만 있다. SQL에서도 읽지 않는다.
        Assert.That(recorder.Queries.Single(), Does.Not.Contain("provider").And.Not.Contain("model_version"));
    }

    [Test]
    [Property("CaseId", "RP-105-DB-01")]
    public async Task ReadAdminPageAsync_ShouldReturnEverySpaceWithExecutorAndLocation()
    {
        var own = await SeedAsync(
            await database.InsertFileAsync(database.MountId, null, "own.pdf"), minutes: 1,
            provider: "magika", modelVersion: "v2");
        var foreign = await SeedAsync(await database.InsertFileAsync(database.ForeignMountId, null, "foreign.pdf"), minutes: 2);
        await using var scope = database.CreateScope();

        var page = RequireSuccess(await scope.FailedAnalyses.ReadAdminPageAsync(null, null, 50));

        await using var sql = await database.OpenConnectionAsync();
        var locations = (await sql.QueryAsync<(long Mount, Guid MountPublicId, Guid SpacePublicId)>("""
            SELECT mount.id, mount.public_id, space.public_id FROM mounts mount JOIN spaces space ON space.id = mount.space_id
            """)).ToDictionary(row => row.Mount);
        Assert.That(page.Items.Select(item =>
                (item.Analysis.AnalysisPublicId, item.SpacePublicId, item.MountPublicId, item.Provider, item.ModelVersion)),
            Is.EqualTo(new (Guid, Guid, Guid, string?, string?)[]
            {
                (foreign, locations[database.ForeignMountId].SpacePublicId,
                    locations[database.ForeignMountId].MountPublicId, null, null),
                (own, locations[database.MountId].SpacePublicId, locations[database.MountId].MountPublicId, "magika", "v2"),
            }));
    }

    [TestCase(FileAnalysisStatus.Pending, 1)]
    [TestCase(FileAnalysisStatus.Processing, 1)]
    [TestCase(FileAnalysisStatus.Completed, 1)]
    [TestCase(FileAnalysisStatus.Pending, 2)]
    [TestCase(FileAnalysisStatus.Completed, 2)]
    [Property("CaseId", "RP-104-DB-02")]
    public async Task ReadPages_ShouldHideFailureSupersededByAnyNewerExecution(FileAnalysisStatus status, int schemaVersion)
    {
        var file = await database.InsertFileAsync(database.MountId, null, "a.pdf");
        await SeedAsync(file, sequence: 1, minutes: 1);
        await SeedAsync(file, status: status, sequence: 2, minutes: 2, schemaVersion: schemaVersion);
        // 다른 유형의 새 실행은 이 실패를 가리지 않는다.
        var other = await SeedAsync(file, FileAnalysisType.Thumbnail, sequence: 1, minutes: 1);

        Assert.That(await MountIdsAsync(), Is.EqualTo(new[] { other }));
        Assert.That(await MountIdsAsync(FileAnalysisType.Metadata), Is.Empty);
        Assert.That(await AdminIdsAsync(), Is.EqualTo(new[] { other }));
    }

    [Test]
    [Property("CaseId", "RP-104-DB-03")]
    public async Task ReadPages_ShouldHideOlderFailureWhenTheNewerExecutionIsOutsideTheCursor()
    {
        // 오래된 실패가 더 늦게 끝났다. 첫 페이지의 cursor는 최신 실행을 이미 지나갔다.
        var file = await database.InsertFileAsync(database.MountId, null, "a.pdf");
        var latest = await SeedAsync(file, sequence: 2, minutes: 9);
        await SeedAsync(file, sequence: 1, minutes: 5);
        var next = await SeedAsync(await database.InsertFileAsync(database.MountId, null, "b.pdf"), minutes: 1);
        await using var scope = database.CreateScope();

        var first = RequireSuccess(await scope.FailedAnalyses.ReadMountPageAsync(database.MountId, null, null, 1));
        var second = RequireSuccess(
            await scope.FailedAnalyses.ReadMountPageAsync(database.MountId, null, first.NextCursor, 1));

        Assert.That(first.Items.Single().AnalysisPublicId, Is.EqualTo(latest));
        Assert.That(second.Items.Single().AnalysisPublicId, Is.EqualTo(next));
        Assert.That(second.NextCursor, Is.Null);
    }

    [TestCase(ErrorCodes.FileAnalysis.ScanDisabled, null, null)]
    [TestCase(ErrorCodes.FileAnalysis.TargetUnavailable, null, null)]
    [TestCase(ProviderFailed, ContentLifecycleStatus.Purging, null)]
    [TestCase(ProviderFailed, ContentLifecycleStatus.Purged, null)]
    [TestCase(ProviderFailed, null, "DELETING")]
    [TestCase(ProviderFailed, null, "DELETED")]
    [Property("CaseId", "RP-104-DB-04")]
    public async Task ReadPages_ShouldExcludeIneligibleExecutionsBeforePagination(
        string errorCode, ContentLifecycleStatus? fileStatus, string? spaceStatus)
    {
        var visible = await SeedAsync(await database.InsertFileAsync(database.OtherMountId, null, "visible.pdf"), minutes: 1);
        var mountId = spaceStatus is null ? database.OtherMountId : database.ForeignMountId;
        // 제외 대상이 visible의 앞뒤에 하나씩 있어도 다음 페이지가 있다고 알리지 않는다.
        foreach (var minutes in new[] { 0, 2 })
        {
            await SeedAsync(
                await database.InsertFileAsync(
                    mountId, null, $"hidden-{minutes}.pdf", status: fileStatus ?? ContentLifecycleStatus.Active),
                errorCode: errorCode, minutes: minutes);
        }

        if (spaceStatus is not null) await SetSpaceStatusAsync(OtherSpaceId, spaceStatus);
        await using var scope = database.CreateScope();

        var admin = RequireSuccess(await scope.FailedAnalyses.ReadAdminPageAsync(null, null, 1));
        var mount = RequireSuccess(await scope.FailedAnalyses.ReadMountPageAsync(mountId, null, null, 1));

        Assert.That(admin.Items.Select(item => item.Analysis.AnalysisPublicId), Is.EqualTo(new[] { visible }));
        Assert.That(admin.NextCursor, Is.Null);
        Assert.That(mount.Items.Select(item => item.AnalysisPublicId),
            Is.EqualTo(spaceStatus is null ? new[] { visible } : []));
        Assert.That(mount.NextCursor, Is.Null);
    }

    [Test]
    [Property("CaseId", "RP-104-DB-05")]
    public async Task ReadPages_ShouldIncludeTrashedFilesAndArchivedLocations()
    {
        var trashed = await SeedAsync(await database.InsertFileAsync(
            database.ForeignMountId, null, "trashed.pdf", status: ContentLifecycleStatus.Trashed));
        await SetSpaceStatusAsync(OtherSpaceId, "ARCHIVED");
        await using var sql = await database.OpenConnectionAsync();
        await sql.ExecuteAsync("UPDATE mounts SET status = 'ARCHIVED', archived_at = @UpdatedAt WHERE id = @Id",
            new { UpdatedAt, Id = database.ForeignMountId });

        Assert.That(await AdminIdsAsync(), Is.EqualTo(new[] { trashed }));
        await using var scope = database.CreateScope();
        var mount = RequireSuccess(await scope.FailedAnalyses.ReadMountPageAsync(database.ForeignMountId, null, null, 10));
        Assert.That(mount.Items.Single().AnalysisPublicId, Is.EqualTo(trashed));
    }

    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    [Property("CaseId", "RP-104-DB-06")]
    public async Task ReadPages_ShouldWalkEqualCompletionTimesWithoutGapsOrDuplicates(int limit)
    {
        var expected = new List<(int Minutes, Guid PublicId)>();
        for (var index = 0; index < 7; index++)
        {
            var file = await database.InsertFileAsync(database.MountId, null, $"file-{index}.pdf");
            var minutes = index < 5 ? 5 : index;
            expected.Add((minutes, await SeedAsync(file, minutes: minutes, publicId: PublicId(index * 5 % 7 + 1))));
            // 유형 필터가 빼는 행은 페이지와 cursor에 끼지 않는다.
            await SeedAsync(file, FileAnalysisType.Thumbnail, minutes: minutes);
        }

        var ordered = expected.OrderByDescending(row => row.Minutes).ThenByDescending(row => row.PublicId.ToString("N"))
            .Select(row => row.PublicId).ToArray();
        await using var scope = database.CreateScope();
        var mount = await WalkAsync(async cursor =>
        {
            var page = RequireSuccess(await scope.FailedAnalyses.ReadMountPageAsync(
                database.MountId, FileAnalysisType.Metadata, cursor, limit));
            return (page.Items.Select(item => item.AnalysisPublicId).ToArray(), page.NextCursor);
        });
        var admin = await WalkAsync(async cursor =>
        {
            var page = RequireSuccess(await scope.FailedAnalyses.ReadAdminPageAsync(FileAnalysisType.Metadata, cursor, limit));
            return (page.Items.Select(item => item.Analysis.AnalysisPublicId).ToArray(), page.NextCursor);
        });

        Assert.That(mount.SelectMany(page => page), Is.EqualTo(ordered));
        Assert.That(admin.SelectMany(page => page), Is.EqualTo(ordered));
        Assert.That(mount, Has.Count.EqualTo((ordered.Length + limit - 1) / limit), "No empty trailing page.");
    }

    [Test]
    [Property("CaseId", "RP-104-DB-07")]
    public async Task ReadPages_ShouldRejectMalformedCursorAndCursorWithoutSortTime()
    {
        await using var scope = database.CreateScope();
        using var recorder = new NpgsqlCommandRecorder();
        foreach (var cursor in new[] { "", "not-a-cursor", KeysetCursor.Issue(Guid.CreateVersion7()) })
        {
            AssertErrorCode(await scope.FailedAnalyses.ReadMountPageAsync(database.MountId, null, cursor, 10),
                ErrorCodes.Common.CursorInvalid);
            AssertErrorCode(await scope.FailedAnalyses.ReadAdminPageAsync(null, cursor, 10),
                ErrorCodes.Common.CursorInvalid);
        }

        Assert.That(recorder.CommandCount, Is.Zero);
    }

    [TestCase(0)]
    [TestCase(101)]
    [Property("CaseId", "RP-104-DB-08")]
    public async Task ReadPages_ShouldRejectLimitOutsideTheContract(int limit)
    {
        await using var scope = database.CreateScope();

        Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => scope.FailedAnalyses.ReadMountPageAsync(database.MountId, null, null, limit));
        Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => scope.FailedAnalyses.ReadAdminPageAsync(null, null, limit));
    }

    private async Task<Guid> SeedAsync(
        SeededEntry file,
        FileAnalysisType type = FileAnalysisType.Metadata,
        FileAnalysisStatus status = FileAnalysisStatus.Failed,
        int sequence = 1,
        int attempt = 1,
        int minutes = 0,
        string? errorCode = ProviderFailed,
        int schemaVersion = 1,
        string? provider = null,
        string? modelVersion = null,
        Guid? publicId = null)
    {
        var id = publicId ?? Guid.CreateVersion7();
        var ended = status is FileAnalysisStatus.Failed or FileAnalysisStatus.Partial or FileAnalysisStatus.Completed;
        await database.InsertFileAnalysisAsync(
            file.Id, type, status, schemaVersion: schemaVersion, executionSequence: sequence, provider: provider,
            modelVersion: modelVersion, attempt: attempt, publicId: id,
            resultJson: status is FileAnalysisStatus.Partial or FileAnalysisStatus.Completed ? "{}" : null,
            errorCode: status is FileAnalysisStatus.Failed or FileAnalysisStatus.Partial ? errorCode : null,
            startedAt: status == FileAnalysisStatus.Pending ? null : CreatedAt,
            completedAt: ended ? CreatedAt.AddMinutes(minutes) : null);
        return id;
    }

    private async Task<Guid[]> MountIdsAsync(FileAnalysisType? type = null)
    {
        await using var scope = database.CreateScope();
        return RequireSuccess(await scope.FailedAnalyses.ReadMountPageAsync(database.MountId, type, null, 100))
            .Items.Select(item => item.AnalysisPublicId).ToArray();
    }

    private async Task<Guid[]> AdminIdsAsync()
    {
        await using var scope = database.CreateScope();
        return RequireSuccess(await scope.FailedAnalyses.ReadAdminPageAsync(null, null, 100))
            .Items.Select(item => item.Analysis.AnalysisPublicId).ToArray();
    }

    private static async Task<List<Guid[]>> WalkAsync(Func<string?, Task<(Guid[] Ids, string? Next)>> read)
    {
        var pages = new List<Guid[]>();
        string? cursor = null;
        do
        {
            var (ids, next) = await read(cursor);
            pages.Add(ids);
            cursor = next;
        }
        while (cursor is not null && pages.Count < 20);

        return pages;
    }

    private async Task SetSpaceStatusAsync(long spaceId, string status)
    {
        await using var sql = await database.OpenConnectionAsync();
        await sql.ExecuteAsync(FileAnalysisRetryRaces.SetSpaceStatusSql, new { SpaceId = spaceId, Status = status, At = UpdatedAt });
    }

    private static Guid PublicId(int value) => Guid.Parse($"00000000-0000-7000-8000-{value:D12}");
}
