using CloudSharp.Core.Abstractions.Persistence.FileAnalyses;
using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.FileAnalyses;
using Dapper;
using NUnit.Framework;
using static CloudSharp.Infrastructure.Tests.Persistence.Repositories.FolderRepositoryAssertions;
using static CloudSharp.Infrastructure.Tests.Persistence.Repositories.FolderRepositoryTestDatabase;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.FileAnalyses;

/// <summary>RP-95~98·108 IFileAnalysisReader와 RP-101~103 IFileAnalysisMaintenanceReader의 PostgreSQL 계약이다.</summary>
[TestFixture]
[Category("Integration")]
[NonParallelizable]
public sealed class FileAnalysisReaderIntegrationTests
{
    private const string ImageJson = """{"magikaGroup":"image","previewKind":"IMAGE"}""";
    private readonly FolderRepositoryTestDatabase database = new("cloudsharp_analysis_reader");

    [OneTimeSetUp]
    public Task StartAsync() => database.StartAsync();

    [SetUp]
    public Task ResetAsync() => database.ResetAsync();

    [OneTimeTearDown]
    public async Task StopAsync() => await database.DisposeAsync();

    [Test]
    [Property("CaseId", "RP-95-DB-01")]
    public async Task ReadAsync_ShouldApplyMountScopeAndFillLocation()
    {
        var file = await database.InsertFileAsync(database.MountId, null, "a.png");
        var publicId = Guid.CreateVersion7();
        var id = await database.InsertFileAnalysisAsync(file.Id, FileAnalysisType.Metadata, publicId: publicId);
        await using var scope = database.CreateScope();

        var unscoped = RequireSuccess(await scope.AnalysisReader.ReadAsync(publicId))!;
        var scoped = RequireSuccess(await scope.AnalysisReader.ReadAsync(database.MountId, publicId))!;

        await using var sql = await database.OpenConnectionAsync();
        var (space, mount) = await sql.QuerySingleAsync<(Guid, Guid)>("""
            SELECT space.public_id, mount.public_id FROM mounts mount JOIN spaces space ON space.id = mount.space_id
            WHERE mount.id = @MountId
            """, new { database.MountId });
        foreach (var snapshot in new[] { unscoped, scoped })
        {
            Assert.That((snapshot.Analysis.Id, snapshot.Analysis.PublicId, snapshot.Analysis.SpaceId, snapshot.Analysis.FilePublicId),
                Is.EqualTo((id, publicId, SpaceId, file.PublicId!.Value)));
            Assert.That((snapshot.SpacePublicId, snapshot.MountPublicId), Is.EqualTo((space, mount)));
        }

        Assert.That(RequireSuccess(await scope.AnalysisReader.ReadAsync(database.OtherMountId, publicId)), Is.Null);
        Assert.That(RequireSuccess(await scope.AnalysisReader.ReadAsync(Guid.CreateVersion7())), Is.Null);
        Assert.That(scope.Context.ChangeTracker.Entries(), Is.Empty);
    }

    [Test]
    [Property("CaseId", "RP-95-DB-02")]
    public async Task Readers_ShouldKeepFinishedExecutionsOfPurgedFiles()
    {
        var file = await database.InsertFileAsync(database.MountId, null, "a.png", status: ContentLifecycleStatus.Purged);
        var publicId = Guid.CreateVersion7();
        var id = await database.InsertFileAnalysisAsync(file.Id, FileAnalysisType.Metadata, FileAnalysisStatus.Failed,
            errorCode: "ANALYSIS_TIMEOUT", completedAt: UpdatedAt, publicId: publicId);
        await using var scope = database.CreateScope();

        Assert.That(RequireSuccess(await scope.AnalysisReader.ReadAsync(publicId))!.Analysis.Status,
            Is.EqualTo(FileAnalysisStatus.Failed));
        Assert.That(RequireSuccess(await scope.AnalysisReader.FindByIdAsync(id))!.PublicId, Is.EqualTo(publicId));
        Assert.That(RequireSuccess(await scope.AnalysisReader.FindByIdAsync(id + 1)), Is.Null);
        Assert.That(RequireSuccess(await scope.AnalysisReader.ReadExistingTypesAsync(file.Id)),
            Is.EquivalentTo(new[] { FileAnalysisType.Metadata }));
        Assert.That(RequireSuccess(await scope.AnalysisReader.ReadExistingTypesAsync(file.Id + 1)), Is.Empty);
    }

    [Test]
    [Property("CaseId", "RP-97-DB-01")]
    public async Task FindLatestAsync_ShouldCompareOnlySequenceAcrossStatusesAndSchemaVersions()
    {
        var file = await database.InsertFileAsync(database.MountId, null, "a.png");
        await SeedMetadataAsync(file, 1, FileAnalysisStatus.Completed);
        var latest = await database.InsertFileAnalysisAsync(
            file.Id, FileAnalysisType.Metadata, schemaVersion: 2, executionSequence: 3, createdAt: CreatedAt.AddDays(-1));
        await SeedMetadataAsync(file, 2, FileAnalysisStatus.Partial);
        await database.InsertFileAnalysisAsync(file.Id, FileAnalysisType.Thumbnail, executionSequence: 9);
        await using var scope = database.CreateScope();

        var found = RequireSuccess(await scope.AnalysisReader.FindLatestAsync(file.Id, FileAnalysisType.Metadata))!;

        Assert.That((found.Id, found.ExecutionSequence, found.SchemaVersion), Is.EqualTo((latest, 3, 2)));
        Assert.That(RequireSuccess(await scope.AnalysisReader.FindLatestAsync(file.Id, FileAnalysisType.MalwareScan)), Is.Null);
    }

    [TestCase(FileAnalysisStatus.Completed, FileAnalysisStatus.Pending)]
    [TestCase(FileAnalysisStatus.Partial, FileAnalysisStatus.Pending)]
    [TestCase(FileAnalysisStatus.Partial, FileAnalysisStatus.Processing)]
    [TestCase(FileAnalysisStatus.Partial, FileAnalysisStatus.Failed)]
    [Property("CaseId", "RP-108-DB-01")]
    public async Task ReadAppliedMetadataAsync_ShouldFollowThePointerInsteadOfTheLatestExecution(
        FileAnalysisStatus applied, FileAnalysisStatus latest)
    {
        var file = await database.InsertFileAsync(database.MountId, null, "a.png");
        await PointAsync(file, await SeedMetadataAsync(file, 1, applied, ImageJson));
        await SeedMetadataAsync(file, 2, latest);
        await using var scope = database.CreateScope();
        using var recorder = new NpgsqlCommandRecorder();

        var metadata = RequireSuccess(await scope.AnalysisReader.ReadAppliedMetadataAsync(file.Id));

        Assert.That(metadata, Is.EqualTo(new FileMetadataReadSnapshot("IMAGE")));
        Assert.That(recorder.Queries, Has.Count.EqualTo(1));
        Assert.That(recorder.Queries.Single(), Does.Not.Contain("tags"));
    }

    [TestCase("""{"magikaGroup":"code"}""", null)]
    [TestCase("""{"magikaGroup":"code","previewKind":null}""", null)]
    [TestCase("""{"magikaGroup":"code","previewKind":7}""", null)]
    [TestCase("""{"magikaGroup":"code","previewKind":"TEXT"}""", "TEXT")]
    [Property("CaseId", "RP-108-DB-02")]
    public async Task ReadAppliedMetadataAsync_ShouldPreserveAppliedResultWithoutKind(string json, string? expected)
    {
        var file = await database.InsertFileAsync(database.MountId, null, "a.txt");
        await PointAsync(file, await SeedMetadataAsync(file, 1, FileAnalysisStatus.Completed, json));
        await using var scope = database.CreateScope();

        Assert.That(RequireSuccess(await scope.AnalysisReader.ReadAppliedMetadataAsync(file.Id)),
            Is.EqualTo(new FileMetadataReadSnapshot(expected)));
    }

    [Test]
    [Property("CaseId", "RP-108-DB-03")]
    public async Task ReadAppliedMetadataAsync_ShouldReturnNullWithoutAnAppliedMetadataResult()
    {
        var unapplied = await database.InsertFileAsync(database.MountId, null, "unapplied.png");
        await SeedMetadataAsync(unapplied, 1, FileAnalysisStatus.Completed, ImageJson);
        // 외래 키는 유형과 상태까지 막지 않는다.
        var wrongType = await database.InsertFileAsync(database.MountId, null, "wrong-type.png");
        await PointAsync(wrongType, await database.InsertFileAnalysisAsync(
            wrongType.Id, FileAnalysisType.Thumbnail, FileAnalysisStatus.Completed, resultJson: ImageJson, completedAt: UpdatedAt));
        var unfinished = await database.InsertFileAsync(database.MountId, null, "unfinished.png");
        await PointAsync(unfinished, await SeedMetadataAsync(unfinished, 1, FileAnalysisStatus.Failed));
        await using var scope = database.CreateScope();

        foreach (var fileId in new[] { unapplied.Id, wrongType.Id, unfinished.Id, long.MaxValue })
            Assert.That(RequireSuccess(await scope.AnalysisReader.ReadAppliedMetadataAsync(fileId)), Is.Null);
    }

    [Test]
    [Property("CaseId", "RP-101-DB-01")]
    public async Task ReadPendingForRedeliveryAsync_ShouldApplySeparateExclusiveCutoffsAndPage()
    {
        var file = await database.InsertFileAsync(database.MountId, null, "a.png");
        var initial = CreatedAt.AddMinutes(10);
        var retry = CreatedAt.AddMinutes(5);
        var tick = TimeSpan.FromMilliseconds(1);
        var sequence = 0;
        async Task<Guid> PendingAsync(int attempt, DateTimeOffset createdAt)
        {
            var id = Guid.CreateVersion7();
            await database.InsertFileAnalysisAsync(file.Id, FileAnalysisType.Metadata, attempt: attempt,
                createdAt: createdAt, executionSequence: ++sequence, publicId: id);
            return id;
        }

        var due = new[] { await PendingAsync(0, initial - tick), await PendingAsync(1, retry - tick) };
        await PendingAsync(0, initial);
        await PendingAsync(1, retry);
        await PendingAsync(2, initial - tick);
        await using var scope = database.CreateScope();

        var all = RequireSuccess(await scope.AnalysisMaintenance.ReadPendingForRedeliveryAsync(initial, retry, 10));
        var first = RequireSuccess(await scope.AnalysisMaintenance.ReadPendingForRedeliveryAsync(initial, retry, 1));
        var second = RequireSuccess(await scope.AnalysisMaintenance.ReadPendingForRedeliveryAsync(
            initial, retry, 1, first.Single().PublicId));

        Assert.That(all.Select(row => row.PublicId), Is.EqualTo(due));
        Assert.That(first.Concat(second).Select(row => row.PublicId), Is.EqualTo(due));
    }

    [Test]
    [Property("CaseId", "RP-102-DB-01")]
    public async Task ReadTimedOutAsync_ShouldExcludeTheCutoffAndOtherTypes()
    {
        var file = await database.InsertFileAsync(database.MountId, null, "a.png");
        var before = CreatedAt.AddMinutes(10);
        async Task<Guid> ProcessingAsync(FileAnalysisType type, DateTimeOffset startedAt, int sequence)
        {
            var id = Guid.CreateVersion7();
            await database.InsertFileAnalysisAsync(file.Id, type, FileAnalysisStatus.Processing, startedAt: startedAt,
                attempt: 1, executionSequence: sequence, publicId: id);
            return id;
        }

        var due = await ProcessingAsync(FileAnalysisType.Metadata, before.AddMilliseconds(-1), 1);
        await ProcessingAsync(FileAnalysisType.Metadata, before, 2);
        await ProcessingAsync(FileAnalysisType.Thumbnail, before.AddMilliseconds(-1), 1);
        await using var scope = database.CreateScope();

        var timedOut = RequireSuccess(await scope.AnalysisMaintenance.ReadTimedOutAsync(FileAnalysisType.Metadata, before, 10));

        Assert.That(timedOut.Select(row => row.PublicId), Is.EqualTo(new[] { due }));
        Assert.That(RequireSuccess(await scope.AnalysisMaintenance.ReadTimedOutAsync(
            FileAnalysisType.Metadata, before, 10, due)), Is.Empty);
    }

    [Test]
    [Property("CaseId", "RP-103-DB-01")]
    public async Task ReadUnplannedFilePublicIdsAsync_ShouldIncludeOnlyTheLowerBoundaryAndEligibleFiles()
    {
        var from = CreatedAt;
        var to = CreatedAt.AddMinutes(10);
        async Task<Guid> FileAsync(string name, DateTimeOffset createdAt, long? mountId = null,
            ContentLifecycleStatus status = ContentLifecycleStatus.Active) =>
            (await database.InsertFileAsync(mountId ?? database.MountId, null, name, status: status, createdAt: createdAt)).PublicId!.Value;

        var expected = new[] { await FileAsync("lower", from), await FileAsync("inside", to.AddMilliseconds(-1)) };
        await FileAsync("upper", to);
        await FileAsync("early", from.AddMilliseconds(-1));
        await FileAsync("purging", from, status: ContentLifecycleStatus.Purging);
        await FileAsync("purged", from, status: ContentLifecycleStatus.Purged);
        await FileAsync("deleting-space", from, database.ForeignMountId);
        var planned = await database.InsertFileAsync(database.MountId, null, "planned", createdAt: from);
        await SeedMetadataAsync(planned, 1, FileAnalysisStatus.Failed);
        await using (var sql = await database.OpenConnectionAsync())
            await sql.ExecuteAsync(FileAnalysisRetryRaces.SetSpaceStatusSql,
                new { SpaceId = OtherSpaceId, Status = "DELETING", At = UpdatedAt });
        await using var scope = database.CreateScope();

        var all = RequireSuccess(await scope.AnalysisMaintenance.ReadUnplannedFilePublicIdsAsync(from, to, 10));
        var rest = RequireSuccess(await scope.AnalysisMaintenance.ReadUnplannedFilePublicIdsAsync(from, to, 10, expected[0]));

        Assert.That(all, Is.EqualTo(expected));
        Assert.That(rest, Is.EqualTo(expected[1..]));
    }

    private Task<long> SeedMetadataAsync(SeededEntry file, int sequence, FileAnalysisStatus status, string? json = null)
    {
        var hasResult = status is FileAnalysisStatus.Completed or FileAnalysisStatus.Partial;
        return database.InsertFileAnalysisAsync(
            file.Id, FileAnalysisType.Metadata, status, executionSequence: sequence,
            resultJson: hasResult ? json ?? ImageJson : null,
            errorCode: status is FileAnalysisStatus.Failed or FileAnalysisStatus.Partial ? "ANALYSIS_TIMEOUT" : null,
            startedAt: status == FileAnalysisStatus.Pending ? null : CreatedAt,
            completedAt: hasResult || status == FileAnalysisStatus.Failed ? UpdatedAt : null);
    }

    private async Task PointAsync(SeededEntry file, long analysisId)
    {
        await using var sql = await database.OpenConnectionAsync();
        await sql.ExecuteAsync("UPDATE files SET latest_metadata_analysis_id = @analysisId WHERE id = @Id",
            new { analysisId, file.Id });
    }
}
