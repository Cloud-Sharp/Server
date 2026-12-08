using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.Domain.Files;
using Dapper;
using Npgsql;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Files;

[TestFixture]
[Explicit]
[Category("Integration")]
[Category("FileRepositoryContract")]
[NonParallelizable]
public sealed class ScanPendingFileReaderIntegrationTests
{
    private FolderRepositoryTestDatabase? database;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        FileRepositoryContractGate.EnsureEnabled();
        database = new FolderRepositoryTestDatabase("cloudsharp_scan_pending_file_reader_tests");
        await database.StartAsync();
    }

    [SetUp]
    public async Task SetUp() => await database!.ResetAsync();

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        if (database is not null)
        {
            await database.DisposeAsync();
        }
    }

    [Test]
    public async Task ReadAsync_RP_44_DB_01_WithMixedAnalyses_ShouldReturnEachEligibleAnalysisBeforeCutoff()
    {
        var cutoff = FolderRepositoryTestDatabase.CreatedAt.AddDays(1);
        var firstFile = await database!.InsertFileAsync(
            database.MountId, null, "First file", version: 3, scanStatus: FileScanStatus.Pending);
        var secondFile = await database.InsertFileAsync(
            database.MountId, null, "Second file", version: 5, scanStatus: FileScanStatus.Pending);
        var firstPendingId = await database.InsertFileAnalysisAsync(
            firstFile.Id, createdAt: cutoff.AddMinutes(-5), executionSequence: 1);
        var firstProcessingId = await database.InsertFileAnalysisAsync(
            firstFile.Id,
            status: FileAnalysisStatus.Processing,
            createdAt: cutoff.AddMinutes(-4),
            executionSequence: 2,
            startedAt: cutoff.AddMinutes(1));
        var secondPendingId = await database.InsertFileAnalysisAsync(
            secondFile.Id, createdAt: cutoff.AddMinutes(-3));
        var atCutoffFile = await database.InsertFileAsync(database.MountId, null, "At cutoff");
        await database.InsertFileAnalysisAsync(atCutoffFile.Id, createdAt: cutoff);
        var afterCutoffFile = await database.InsertFileAsync(database.MountId, null, "After cutoff");
        await database.InsertFileAnalysisAsync(
            afterCutoffFile.Id,
            status: FileAnalysisStatus.Processing,
            createdAt: cutoff.AddMinutes(1),
            startedAt: cutoff.AddMinutes(2));
        var metadataFile = await database.InsertFileAsync(database.MountId, null, "Metadata");
        await database.InsertFileAnalysisAsync(
            metadataFile.Id,
            analysisType: FileAnalysisType.Metadata,
            createdAt: cutoff.AddMinutes(-6));
        var completedFile = await database.InsertFileAsync(database.MountId, null, "Completed");
        await database.InsertFileAnalysisAsync(
            completedFile.Id,
            status: FileAnalysisStatus.Completed,
            createdAt: cutoff.AddMinutes(-7),
            resultJson: "{}",
            startedAt: cutoff.AddMinutes(-7),
            completedAt: cutoff.AddMinutes(-6));
        await using var sql = await database.OpenConnectionAsync();
        var before = await ReadAnalysisStatesAsync(sql);
        await using var scope = database.CreateScope();
        await using var transaction = await scope.Context.Database.BeginTransactionAsync();

        var batch = FolderRepositoryAssertions.RequireSuccess(
            await scope.ScanPendingFiles.ReadAsync(cutoff, 50));

        Assert.Multiple(() =>
        {
            Assert.That(batch.Select(item => item.AnalysisId), Is.EqualTo(new[]
            {
                firstPendingId,
                firstProcessingId,
                secondPendingId,
            }));
            Assert.That(batch[0].File.Id, Is.EqualTo(firstFile.Id));
            Assert.That(batch[1].File.Id, Is.EqualTo(firstFile.Id));
            Assert.That(batch[1].File, Is.Not.SameAs(batch[0].File));
            Assert.That(batch[2].File.Id, Is.EqualTo(secondFile.Id));
            Assert.That(scope.Context.Database.CurrentTransaction, Is.SameAs(transaction));
            Assert.That(scope.Context.ChangeTracker.Entries(), Is.Empty);
        });
        FileRepositoryAssertions.AssertMatchesRow(
            batch[0].File, await FileRepositoryAssertions.ReadRowsAsync(sql, firstFile.Id));
        FileRepositoryAssertions.AssertMatchesRow(
            batch[2].File, await FileRepositoryAssertions.ReadRowsAsync(sql, secondFile.Id));
        Assert.That(await ReadAnalysisStatesAsync(sql), Is.EqualTo(before));
    }

    [Test]
    public async Task ReadAsync_RP_44_DB_02_WithOriginalCutoffOnNextBatch_ShouldExcludeLaterAnalysis()
    {
        var cutoff = FolderRepositoryTestDatabase.CreatedAt.AddDays(1);
        var files = new[]
        {
            await database!.InsertFileAsync(database.MountId, null, "First"),
            await database.InsertFileAsync(database.MountId, null, "Second"),
            await database.InsertFileAsync(database.MountId, null, "Third"),
        };
        var analysisIds = new[]
        {
            await database.InsertFileAnalysisAsync(files[0].Id, createdAt: cutoff.AddMinutes(-3)),
            await database.InsertFileAnalysisAsync(files[1].Id, createdAt: cutoff.AddMinutes(-2)),
            await database.InsertFileAnalysisAsync(files[2].Id, createdAt: cutoff.AddMinutes(-1)),
        };
        await using var scope = database.CreateScope();

        await using (var firstTransaction = await scope.Context.Database.BeginTransactionAsync())
        {
            var firstBatch = FolderRepositoryAssertions.RequireSuccess(
                await scope.ScanPendingFiles.ReadAsync(cutoff, 2));
            Assert.Multiple(() =>
            {
                Assert.That(firstBatch.Select(item => item.AnalysisId), Is.EqualTo(analysisIds.Take(2)));
                Assert.That(firstBatch.Select(item => item.File.Id), Is.EqualTo(files.Take(2).Select(file => file.Id)));
            });
            await firstTransaction.CommitAsync();
        }

        await using (var sql = await database.OpenConnectionAsync())
        {
            await sql.ExecuteAsync("""
                UPDATE file_analyses
                SET status = 'COMPLETED', started_at = COALESCE(started_at, @CompletedAt),
                    result_json = '{}'::jsonb, completed_at = @CompletedAt
                WHERE id = ANY(@AnalysisIds)
                """, new { AnalysisIds = analysisIds.Take(2).ToArray(), CompletedAt = cutoff.AddMinutes(1) });
        }

        var laterAnalysisId = await database.InsertFileAnalysisAsync(
            files[2].Id, createdAt: cutoff.AddMinutes(2), executionSequence: 2);
        await using var secondTransaction = await scope.Context.Database.BeginTransactionAsync();

        var secondBatch = FolderRepositoryAssertions.RequireSuccess(
            await scope.ScanPendingFiles.ReadAsync(cutoff, 2));

        Assert.Multiple(() =>
        {
            Assert.That(secondBatch, Has.Count.EqualTo(1));
            Assert.That(secondBatch[0].AnalysisId, Is.EqualTo(analysisIds[2]));
            Assert.That(secondBatch[0].AnalysisId, Is.Not.EqualTo(laterAnalysisId));
            Assert.That(secondBatch[0].File.Id, Is.EqualTo(files[2].Id));
            Assert.That(scope.Context.ChangeTracker.Entries(), Is.Empty);
        });
        await secondTransaction.CommitAsync();
    }

    [Test]
    public async Task ReadAsync_RP_44_DB_03_WithOnlyLaterOrTerminalAnalyses_ShouldReturnEmptyBatch()
    {
        var cutoff = FolderRepositoryTestDatabase.CreatedAt.AddDays(1);
        var laterFile = await database!.InsertFileAsync(database.MountId, null, "Later");
        await database.InsertFileAnalysisAsync(laterFile.Id, createdAt: cutoff.AddMinutes(1));
        var completedFile = await database.InsertFileAsync(database.MountId, null, "Completed");
        await database.InsertFileAnalysisAsync(
            completedFile.Id,
            status: FileAnalysisStatus.Completed,
            createdAt: cutoff.AddMinutes(-1),
            resultJson: "{}",
            completedAt: cutoff.AddMinutes(-1));
        await using var scope = database.CreateScope();
        await using var transaction = await scope.Context.Database.BeginTransactionAsync();

        var batch = FolderRepositoryAssertions.RequireSuccess(
            await scope.ScanPendingFiles.ReadAsync(cutoff, 10));

        Assert.That(batch, Is.Empty);
    }

    private static async Task<IReadOnlyList<AnalysisStateRow>> ReadAnalysisStatesAsync(NpgsqlConnection sql) =>
        (await sql.QueryAsync<AnalysisStateRow>("""
            SELECT id AS "Id", status::text AS "Status", created_at AS "CreatedAt",
                started_at AS "StartedAt", completed_at AS "CompletedAt",
                result_json AS "ResultJson", error_code AS "ErrorCode"
            FROM file_analyses
            ORDER BY id
            """)).AsList();

    private sealed record AnalysisStateRow(
        long Id,
        string Status,
        DateTime CreatedAt,
        DateTime? StartedAt,
        DateTime? CompletedAt,
        string? ResultJson,
        string? ErrorCode);
}
