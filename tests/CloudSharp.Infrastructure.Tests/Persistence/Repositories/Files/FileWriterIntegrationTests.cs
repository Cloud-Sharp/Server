using System.Text.RegularExpressions;
using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Infrastructure.Persistence.Entities;
using Dapper;
using FluentResults;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;
using File = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Files;

[TestFixture]
[Explicit]
[Category("Integration")]
[Category("FileRepositoryContract")]
[NonParallelizable]
public sealed class FileWriterIntegrationTests
{
    private const string CompetingName = "Competing name";
    private FolderRepositoryTestDatabase? database;

    public enum TrackedFileRows
    {
        Neither,
        EntryOnly,
        FileOnly,
        Both,
    }

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        FileRepositoryContractGate.EnsureEnabled();
        database = new FolderRepositoryTestDatabase("cloudsharp_file_writer_tests");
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
    public async Task UpdateAsync_RP_37_DB_01_WithoutActiveTransaction_ShouldPropagateExceptionWithoutWriting()
    {
        var seeded = await database!.InsertFileAsync(database.MountId, null, "Original", version: 5);
        await using var scope = database.CreateScope();
        var snapshot = await LoadSnapshotAsync(scope, seeded.Id);
        FolderRepositoryAssertions.AssertSuccess(
            snapshot.Rename("Changed", FolderRepositoryTestDatabase.UpdatedAt.AddMinutes(1)));
        await using var independent = await database.OpenConnectionAsync();
        var before = await FileRepositoryAssertions.ReadRowsAsync(independent, seeded.Id);
        Assert.That(scope.Context.Database.CurrentTransaction, Is.Null);

        Assert.ThrowsAsync<InvalidOperationException>(
            () => scope.FileWriter.UpdateAsync(snapshot, expectedVersion: 5));

        var after = await FileRepositoryAssertions.ReadRowsAsync(independent, seeded.Id);
        Assert.That(after, Is.EqualTo(before));
    }

    [Test]
    public async Task UpdateAsync_RP_37_DB_02_TwiceInOneTransaction_ShouldSaveCommonAndFileRowsAtCommit()
    {
        var mountId = database!.MountId;
        var seeded = await database.InsertFileAsync(mountId, null, "First name", version: 5);
        var parent = await database.InsertFolderAsync(mountId, null, "Destination");
        var changedAt = FolderRepositoryTestDatabase.UpdatedAt.AddMinutes(1);
        var renamedAt = changedAt.AddMinutes(1);
        await using var independent = await database.OpenConnectionAsync();
        await using var scope = database.CreateScope();
        await using var holder = await FolderRepositoryLocking.HoldAsync(scope, mountId, ContentTreeLockMode.Shared);

        var snapshot = FolderRepositoryAssertions.RequireSuccess(
            await scope.FileReader.ReadAsync(mountId, seeded.PublicId!.Value))!.File;
        FolderRepositoryAssertions.AssertSuccess(snapshot.UpdateNameAndParent("Second name", parent.Id, changedAt));
        FolderRepositoryAssertions.AssertSuccess(await scope.FileWriter.UpdateAsync(snapshot, expectedVersion: 5));

        var beforeSave = await scope.FindEntryAsync(seeded.Id);
        Assert.Multiple(() =>
        {
            Assert.That(beforeSave!.Name, Is.EqualTo("First name"));
            Assert.That(beforeSave.ParentFolderId, Is.Null);
            Assert.That(beforeSave.Version, Is.EqualTo(5));
        });

        FolderRepositoryAssertions.AssertSuccess(await scope.UnitOfWork.SaveChangesAsync());

        var reread = FolderRepositoryAssertions.RequireSuccess(
            await scope.FileReader.ReadAsync(mountId, seeded.PublicId!.Value))!;
        var independentBeforeCommit = await FileRepositoryAssertions.ReadEntryAsync(independent, seeded.Id);
        Assert.Multiple(() =>
        {
            Assert.That(reread.File.Name, Is.EqualTo("Second name"));
            Assert.That(reread.ParentFolderPublicId, Is.EqualTo(parent.PublicId));
            Assert.That(reread.File.Version, Is.EqualTo(6));
            Assert.That(independentBeforeCommit.Name, Is.EqualTo("First name"));
            Assert.That(independentBeforeCommit.ParentFolderId, Is.Null);
            Assert.That(independentBeforeCommit.Version, Is.EqualTo(5));
        });

        FolderRepositoryAssertions.AssertSuccess(reread.File.Rename("Third name", renamedAt));
        FolderRepositoryAssertions.AssertSuccess(await scope.FileWriter.UpdateAsync(reread.File, expectedVersion: 6));
        FolderRepositoryAssertions.AssertSuccess(await scope.UnitOfWork.SaveChangesAsync());
        await holder.CommitAsync();

        var stored = await FileRepositoryAssertions.ReadRowsAsync(independent, seeded.Id);
        Assert.Multiple(() =>
        {
            Assert.That(stored.Entry.Id, Is.EqualTo(stored.Storage.Id));
            Assert.That(stored.Entry.MountId, Is.EqualTo(mountId));
            Assert.That(stored.Storage.MountId, Is.EqualTo(mountId));
            Assert.That(stored.Entry.ParentFolderId, Is.EqualTo(parent.Id));
            Assert.That(stored.Entry.Name, Is.EqualTo("Third name"));
            Assert.That(stored.Entry.NormalizedName, Is.EqualTo("THIRD NAME"));
            Assert.That(stored.Entry.Version, Is.EqualTo(7));
            Assert.That(stored.Entry.UpdatedAt, Is.EqualTo(renamedAt));
        });
    }

    [TestCase(TrackedFileRows.Neither)]
    [TestCase(TrackedFileRows.EntryOnly)]
    [TestCase(TrackedFileRows.FileOnly)]
    [TestCase(TrackedFileRows.Both)]
    public async Task UpdateAsync_RP_37_DB_03_WhenReleasingMalware_ShouldReuseTrackedRowsAndPreserveStorageColumns(
        TrackedFileRows trackedRows)
    {
        var seeded = await database!.InsertFileAsync(
            database.MountId,
            null,
            "Malicious file",
            version: 5,
            scanStatus: FileScanStatus.Malicious,
            storageProvider: "s3",
            sizeBytes: 4096,
            mimeType: "application/pdf",
            sha256Checksum: new string('b', 64));
        var completedAt = FolderRepositoryTestDatabase.UpdatedAt;
        var metadataAnalysisId = await database.InsertFileAnalysisAsync(
            seeded.Id,
            FileAnalysisType.Metadata,
            FileAnalysisStatus.Completed,
            resultJson: "{}",
            startedAt: completedAt.AddMinutes(-1),
            completedAt: completedAt);
        var thumbnailAnalysisId = await database.InsertFileAnalysisAsync(
            seeded.Id,
            FileAnalysisType.Thumbnail,
            FileAnalysisStatus.Completed,
            resultJson: "{}",
            startedAt: completedAt.AddMinutes(-1),
            completedAt: completedAt);
        await using var independent = await database.OpenConnectionAsync();
        await independent.ExecuteAsync("""
            UPDATE files
            SET latest_metadata_analysis_id = @MetadataAnalysisId,
                latest_thumbnail_analysis_id = @ThumbnailAnalysisId
            WHERE id = @Id
            """, new { Id = seeded.Id, MetadataAnalysisId = metadataAnalysisId, ThumbnailAnalysisId = thumbnailAnalysisId });
        var before = await FileRepositoryAssertions.ReadRowsAsync(independent, seeded.Id);
        await using var scope = database.CreateScope();
        var (trackedEntry, trackedFile) = await TrackRowsAsync(scope, seeded.Id, trackedRows);
        var snapshot = await LoadSnapshotAsync(scope, seeded.Id);
        var releasedAt = FolderRepositoryTestDatabase.UpdatedAt.AddMinutes(1);
        FolderRepositoryAssertions.AssertSuccess(snapshot.ReleaseMalware(releasedAt));
        await using var holder = await FolderRepositoryLocking.HoldAsync(
            scope, database.MountId, ContentTreeLockMode.Shared);
        using var recorder = new NpgsqlCommandRecorder();

        FolderRepositoryAssertions.AssertSuccess(await scope.FileWriter.UpdateAsync(snapshot, expectedVersion: 5));

        AssertTrackedInstance(scope, seeded.Id, trackedEntry, trackedFile);
        FolderRepositoryAssertions.AssertSuccess(await scope.UnitOfWork.SaveChangesAsync());

        var update = recorder.Statements.SingleOrDefault(statement =>
            Regex.IsMatch(statement, @"\bUPDATE\s+(?:\w+\.)?""?files""?\b", RegexOptions.IgnoreCase));
        Assert.That(update, Is.Not.Null, "The save must update the files row.");
        var columns = GetUpdatedColumns(update!);
        Assert.Multiple(() =>
        {
            Assert.That(columns, Does.Contain("malware_released_at"));
            Assert.That(columns.All(column => column is "scan_status" or "malware_released_at"), Is.True, update);
        });

        await holder.CommitAsync();

        var after = await FileRepositoryAssertions.ReadRowsAsync(independent, seeded.Id);
        Assert.Multiple(() =>
        {
            Assert.That(after.Entry with
            {
                Version = before.Entry.Version,
                UpdatedAt = before.Entry.UpdatedAt,
            }, Is.EqualTo(before.Entry));
            Assert.That(after.Entry.Version, Is.EqualTo(6));
            Assert.That(after.Entry.UpdatedAt, Is.EqualTo(releasedAt));
            Assert.That(after.Storage with { MalwareReleasedAt = before.Storage.MalwareReleasedAt }, Is.EqualTo(before.Storage));
            Assert.That(after.Storage.ScanStatus, Is.EqualTo("MALICIOUS"));
            Assert.That(after.Storage.MalwareReleasedAt, Is.EqualTo(releasedAt));
            Assert.That(after.Storage.LatestMetadataAnalysisId, Is.EqualTo(metadataAnalysisId));
            Assert.That(after.Storage.LatestThumbnailAnalysisId, Is.EqualTo(thumbnailAnalysisId));
        });
    }

    [Test]
    public async Task UpdateAsync_RP_37_DB_04_WithStaleSnapshotAfterTwoRenames_ShouldReturnPreconditionFailed()
    {
        var seeded = await database!.InsertFileAsync(database.MountId, null, "Original", version: 5);
        await using var scope = database.CreateScope();
        var snapshot = await LoadSnapshotAsync(scope, seeded.Id);
        var committedAt = await CommitCompetingRenameAsync(seeded.Id);
        FolderRepositoryAssertions.AssertSuccess(snapshot.Rename("A first name", committedAt.AddMinutes(1)));
        FolderRepositoryAssertions.AssertSuccess(snapshot.Rename("A second name", committedAt.AddMinutes(2)));
        Assert.That(snapshot.Version, Is.EqualTo(7));
        await using var holder = await FolderRepositoryLocking.HoldAsync(
            scope, database.MountId, ContentTreeLockMode.Shared);
        FolderRepositoryAssertions.AssertSuccess(await scope.FileWriter.UpdateAsync(snapshot, expectedVersion: 5));

        var saved = await scope.UnitOfWork.SaveChangesAsync();

        FolderRepositoryAssertions.AssertErrorCode(saved, ErrorCodes.Common.PreconditionFailed);
        await holder.RollbackAsync();

        await using var independent = await database.OpenConnectionAsync();
        var stored = await FileRepositoryAssertions.ReadEntryAsync(independent, seeded.Id);
        Assert.Multiple(() =>
        {
            Assert.That(stored.Name, Is.EqualTo(CompetingName));
            Assert.That(stored.NormalizedName, Is.EqualTo(CompetingName.ToUpperInvariant()));
            Assert.That(stored.Version, Is.EqualTo(6));
            Assert.That(stored.UpdatedAt, Is.EqualTo(committedAt));
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task UpdateAsync_RP_37_DB_05_WithTrackedUnchangedRows_ShouldCheckExpectedVersion(
        bool concurrentRename)
    {
        var seeded = await database!.InsertFileAsync(database.MountId, null, "Original", version: 5);
        await using var independent = await database.OpenConnectionAsync();
        var before = await FileRepositoryAssertions.ReadRowsAsync(independent, seeded.Id);
        await using var scope = database.CreateScope();
        var snapshot = await LoadSnapshotAsync(scope, seeded.Id, track: true);
        Assert.Multiple(() =>
        {
            Assert.That(scope.Context.Files.Local.Single().Id, Is.EqualTo(seeded.Id));
            Assert.That(scope.Context.DirectoryEntries.Local.Single().Id, Is.EqualTo(seeded.Id));
        });
        var committedAt = concurrentRename ? await CommitCompetingRenameAsync(seeded.Id) : before.Entry.UpdatedAt;
        await using var holder = await FolderRepositoryLocking.HoldAsync(
            scope, database.MountId, ContentTreeLockMode.Shared);
        FolderRepositoryAssertions.AssertSuccess(await scope.FileWriter.UpdateAsync(snapshot, expectedVersion: 5));

        var saved = await scope.UnitOfWork.SaveChangesAsync();

        if (concurrentRename)
        {
            FolderRepositoryAssertions.AssertErrorCode(saved, ErrorCodes.Common.PreconditionFailed);
            await holder.RollbackAsync();
        }
        else
        {
            FolderRepositoryAssertions.AssertSuccess(saved);
            await holder.CommitAsync();
        }

        var after = await FileRepositoryAssertions.ReadRowsAsync(independent, seeded.Id);
        if (concurrentRename)
        {
            Assert.Multiple(() =>
            {
                Assert.That(after.Entry.Name, Is.EqualTo(CompetingName));
                Assert.That(after.Entry.Version, Is.EqualTo(6));
                Assert.That(after.Entry.UpdatedAt, Is.EqualTo(committedAt));
                Assert.That(after.Storage, Is.EqualTo(before.Storage));
            });
        }
        else
        {
            Assert.That(after, Is.EqualTo(before));
        }
    }

    [Test]
    public async Task UpdateAsync_RP_37_DB_06_WhenScanCommitWins_ShouldRejectStaleRenameWithoutMountLock()
    {
        var mountId = database!.MountId;
        var seeded = await database.InsertFileAsync(
            mountId, null, "Original", version: 5, scanStatus: FileScanStatus.Pending);
        await using var firstScope = database.CreateScope();
        await using var secondScope = database.CreateScope();
        var first = await LoadSnapshotAsync(firstScope, seeded.Id);
        var second = await LoadSnapshotAsync(secondScope, seeded.Id);
        var scanCommittedAt = FolderRepositoryTestDatabase.UpdatedAt.AddMinutes(1);
        FolderRepositoryAssertions.AssertSuccess(second.MarkScanMalicious(scanCommittedAt));
        await using (var secondTransaction = await secondScope.Context.Database.BeginTransactionAsync())
        {
            FolderRepositoryAssertions.AssertSuccess(await secondScope.FileWriter.UpdateAsync(second, expectedVersion: 5));
            FolderRepositoryAssertions.AssertSuccess(await secondScope.UnitOfWork.SaveChangesAsync());
            await secondTransaction.CommitAsync();
        }

        FolderRepositoryAssertions.AssertSuccess(first.Rename("Late rename", scanCommittedAt.AddMinutes(1)));
        await using var holder = await FolderRepositoryLocking.HoldAsync(firstScope, mountId, ContentTreeLockMode.Shared);
        FolderRepositoryAssertions.AssertSuccess(await firstScope.FileWriter.UpdateAsync(first, expectedVersion: 5));

        var saved = await firstScope.UnitOfWork.SaveChangesAsync();

        FolderRepositoryAssertions.AssertErrorCode(saved, ErrorCodes.Common.PreconditionFailed);
        await holder.RollbackAsync();

        await using var independent = await database.OpenConnectionAsync();
        var stored = await FileRepositoryAssertions.ReadRowsAsync(independent, seeded.Id);
        Assert.Multiple(() =>
        {
            Assert.That(stored.Entry.Name, Is.EqualTo("Original"));
            Assert.That(stored.Entry.ParentFolderId, Is.Null);
            Assert.That(stored.Entry.Version, Is.EqualTo(6));
            Assert.That(stored.Entry.UpdatedAt, Is.EqualTo(scanCommittedAt));
            Assert.That(stored.Storage.ScanStatus, Is.EqualTo("MALICIOUS"));
            Assert.That(stored.Storage.MalwareReleasedAt, Is.Null);
        });
    }

    [Test]
    public async Task UpdateAsync_RP_37_DB_07_WhenConcurrentMovesTakeSameName_ShouldReturnContentNameConflict()
    {
        var mountId = database!.MountId;
        var parent = await database.InsertFolderAsync(mountId, null, "Destination");
        var winner = await database.InsertFileAsync(mountId, null, "Winner", version: 5);
        var loser = await database.InsertFileAsync(mountId, null, "Loser", version: 5);
        var changedAt = FolderRepositoryTestDatabase.UpdatedAt.AddMinutes(1);
        await using var winnerScope = database.CreateScope();
        await using var loserScope = database.CreateScope();
        await using var winnerLock = await FolderRepositoryLocking.HoldAsync(winnerScope, mountId, ContentTreeLockMode.Shared);
        await using var loserLock = await FolderRepositoryLocking.HoldAsync(loserScope, mountId, ContentTreeLockMode.Shared);
        var winnerSnapshot = await LoadSnapshotAsync(winnerScope, winner.Id);
        var loserSnapshot = await LoadSnapshotAsync(loserScope, loser.Id);

        foreach (var (scope, excludedId) in new[] { (winnerScope, winner.Id), (loserScope, loser.Id) })
        {
            var occupied = FolderRepositoryAssertions.RequireSuccess(
                await scope.NameConflicts.ExistsAsync(mountId, parent.Id, "REPORT", excludedId));
            Assert.That(occupied, Is.False);
        }

        FolderRepositoryAssertions.AssertSuccess(winnerSnapshot.UpdateNameAndParent("Report", parent.Id, changedAt));
        FolderRepositoryAssertions.AssertSuccess(loserSnapshot.UpdateNameAndParent("report", parent.Id, changedAt));
        FolderRepositoryAssertions.AssertSuccess(await winnerScope.FileWriter.UpdateAsync(winnerSnapshot, expectedVersion: 5));
        FolderRepositoryAssertions.AssertSuccess(await loserScope.FileWriter.UpdateAsync(loserSnapshot, expectedVersion: 5));
        FolderRepositoryAssertions.AssertSuccess(await winnerScope.UnitOfWork.SaveChangesAsync());
        await winnerLock.CommitAsync();

        var lateSave = await loserScope.UnitOfWork.SaveChangesAsync();

        FolderRepositoryAssertions.AssertErrorCode(lateSave, ErrorCodes.Content.NameConflict);
        await loserLock.RollbackAsync();

        await using var independent = await database.OpenConnectionAsync();
        var reports = await independent.QueryAsync<long>("""
            SELECT id FROM directory_entries
            WHERE mount_id = @MountId AND parent_folder_id = @ParentFolderId AND normalized_name = 'REPORT'
            """, new { MountId = mountId, ParentFolderId = parent.Id });
        var loserRow = await FileRepositoryAssertions.ReadEntryAsync(independent, loser.Id);
        Assert.Multiple(() =>
        {
            Assert.That(reports, Is.EqualTo(new[] { winner.Id }));
            Assert.That(loserRow.Name, Is.EqualTo("Loser"));
            Assert.That(loserRow.NormalizedName, Is.EqualTo("LOSER"));
            Assert.That(loserRow.ParentFolderId, Is.Null);
            Assert.That(loserRow.Version, Is.EqualTo(5));
        });
    }

    [Test]
    public async Task UpdateAsync_RP_37_DB_08_WhenExecutorOperationFails_ShouldRollbackBothRows()
    {
        var seeded = await database!.InsertFileAsync(
            database.MountId, null, "Original", version: 5, scanStatus: FileScanStatus.Pending);
        await using var independent = await database.OpenConnectionAsync();
        var before = await FileRepositoryAssertions.ReadRowsAsync(independent, seeded.Id);
        await using var scope = database.CreateScope();
        var snapshot = await LoadSnapshotAsync(scope, seeded.Id);
        var renamedAt = FolderRepositoryTestDatabase.UpdatedAt.AddMinutes(1);
        var scannedAt = renamedAt.AddMinutes(1);

        var executed = await scope.Executor.ExecuteAsync(async cancellationToken =>
        {
            var locked = await scope.TreeLock.AcquireAsync(
                database.MountId, ContentTreeLockMode.Shared, cancellationToken);
            FolderRepositoryAssertions.AssertSuccess(locked);
            FolderRepositoryAssertions.AssertSuccess(snapshot.Rename("Changed", renamedAt));
            FolderRepositoryAssertions.AssertSuccess(snapshot.MarkScanMalicious(scannedAt));
            FolderRepositoryAssertions.AssertSuccess(
                await scope.FileWriter.UpdateAsync(snapshot, expectedVersion: 5, cancellationToken));
            FolderRepositoryAssertions.AssertSuccess(await scope.UnitOfWork.SaveChangesAsync(cancellationToken));

            var rows = await scope.QuerySqlAsync<(string Name, string ScanStatus, long Version)>("""
                SELECT entry.name, file.scan_status::text, entry.version
                FROM directory_entries AS entry
                JOIN files AS file ON file.id = entry.id AND file.mount_id = entry.mount_id
                WHERE entry.id = @Id
                """, new { Id = seeded.Id }, cancellationToken);
            Assert.Multiple(() =>
            {
                Assert.That(rows.Single().Name, Is.EqualTo("Changed"));
                Assert.That(rows.Single().ScanStatus, Is.EqualTo("MALICIOUS"));
                Assert.That(rows.Single().Version, Is.EqualTo(snapshot.Version));
            });
            return Result.Fail("Intentional rollback");
        });

        Assert.That(executed.IsFailed, Is.True);
        var after = await FileRepositoryAssertions.ReadRowsAsync(independent, seeded.Id);
        Assert.That(after, Is.EqualTo(before));
    }

    [TestCase(FileScanStatus.Pending)]
    [TestCase(FileScanStatus.Malicious)]
    public async Task UpdateAsync_RP_37_DB_11_WithStaleScanChange_ShouldPreserveCompetingCommitAndScanState(
        FileScanStatus initialScanStatus)
    {
        var mountId = database!.MountId;
        var seeded = await database.InsertFileAsync(
            mountId, null, "Original", version: 5, scanStatus: initialScanStatus);
        await using var firstScope = database.CreateScope();
        await using var secondScope = database.CreateScope();
        var first = await LoadSnapshotAsync(firstScope, seeded.Id);
        var second = await LoadSnapshotAsync(secondScope, seeded.Id);
        var committedAt = FolderRepositoryTestDatabase.UpdatedAt.AddMinutes(1);
        FolderRepositoryAssertions.AssertSuccess(second.Rename(CompetingName, committedAt));
        await using (var holder = await FolderRepositoryLocking.HoldAsync(secondScope, mountId, ContentTreeLockMode.Shared))
        {
            FolderRepositoryAssertions.AssertSuccess(await secondScope.FileWriter.UpdateAsync(second, expectedVersion: 5));
            FolderRepositoryAssertions.AssertSuccess(await secondScope.UnitOfWork.SaveChangesAsync());
            await holder.CommitAsync();
        }

        var executed = await firstScope.Executor.ExecuteAsync(async cancellationToken =>
        {
            var changedAt = committedAt.AddMinutes(1);
            var changed = initialScanStatus == FileScanStatus.Pending
                ? first.MarkScanMalicious(changedAt)
                : first.ReleaseMalware(changedAt);
            FolderRepositoryAssertions.AssertSuccess(changed);
            FolderRepositoryAssertions.AssertSuccess(
                await firstScope.FileWriter.UpdateAsync(first, expectedVersion: 5, cancellationToken));
            var saved = await firstScope.UnitOfWork.SaveChangesAsync(cancellationToken);
            FolderRepositoryAssertions.AssertErrorCode(saved, ErrorCodes.Common.PreconditionFailed);
            return Result.Fail("Rollback after optimistic concurrency failure");
        });

        Assert.That(executed.IsFailed, Is.True);
        await using var independent = await database.OpenConnectionAsync();
        var stored = await FileRepositoryAssertions.ReadRowsAsync(independent, seeded.Id);
        Assert.Multiple(() =>
        {
            Assert.That(stored.Entry.Name, Is.EqualTo(CompetingName));
            Assert.That(stored.Entry.Version, Is.EqualTo(6));
            Assert.That(stored.Entry.UpdatedAt, Is.EqualTo(committedAt));
            Assert.That(stored.Storage.ScanStatus, Is.EqualTo(FolderRepositoryTestDatabase.ToLabel(initialScanStatus)));
            Assert.That(stored.Storage.MalwareReleasedAt, Is.Null);
        });
    }

    private static async Task<File> LoadSnapshotAsync(FolderRepositoryScope scope, long id, bool track = false)
    {
        var files = scope.Context.Files.Include(file => file.Entry);
        var entity = await (track ? files : files.AsNoTracking()).SingleAsync(file => file.Id == id);
        return entity.ToDomain();
    }

    private static async Task<(DirectoryEntryEntity? Entry, FileEntity? File)> TrackRowsAsync(
        FolderRepositoryScope scope, long id, TrackedFileRows rows)
    {
        switch (rows)
        {
            case TrackedFileRows.EntryOnly:
                return (await scope.Context.DirectoryEntries.SingleAsync(entry => entry.Id == id), null);
            case TrackedFileRows.FileOnly:
                return (null, await scope.Context.Files.SingleAsync(file => file.Id == id));
            case TrackedFileRows.Both:
                var file = await scope.Context.Files.Include(candidate => candidate.Entry).SingleAsync(candidate => candidate.Id == id);
                return (file.Entry, file);
            default:
                return (null, null);
        }
    }

    private static void AssertTrackedInstance(
        FolderRepositoryScope scope,
        long id,
        DirectoryEntryEntity? trackedEntry,
        FileEntity? trackedFile)
    {
        if (trackedEntry is not null)
        {
            Assert.That(scope.Context.DirectoryEntries.Local.Single(entry => entry.Id == id), Is.SameAs(trackedEntry));
        }

        if (trackedFile is not null)
        {
            Assert.That(scope.Context.Files.Local.Single(file => file.Id == id), Is.SameAs(trackedFile));
        }
    }

    private static string[] GetUpdatedColumns(string statement)
    {
        var set = Regex.Match(
            statement,
            @"\bSET\b(?<columns>.*?)\bWHERE\b",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
        Assert.That(set.Success, Is.True, statement);
        return set.Groups["columns"].Value
            .Split(',', StringSplitOptions.TrimEntries)
            .Select(part => Regex.Match(
                part,
                @"^(?:\w+\.)?""?(?<column>[a-z_][a-z0-9_]*)""?\s*=",
                RegexOptions.IgnoreCase))
            .Where(match => match.Success)
            .Select(match => match.Groups["column"].Value.ToLowerInvariant())
            .ToArray();
    }

    private async Task<DateTimeOffset> CommitCompetingRenameAsync(long id)
    {
        var committedAt = FolderRepositoryTestDatabase.UpdatedAt.AddMinutes(1);
        await using var competitor = await database!.OpenConnectionAsync();
        await competitor.ExecuteAsync("""
            UPDATE directory_entries
            SET name = @Name, normalized_name = @NormalizedName, version = 6, updated_at = @UpdatedAt
            WHERE id = @Id
            """, new
            {
                Id = id,
                Name = CompetingName,
                NormalizedName = CompetingName.ToUpperInvariant(),
                UpdatedAt = committedAt,
            });
        return committedAt;
    }
}
