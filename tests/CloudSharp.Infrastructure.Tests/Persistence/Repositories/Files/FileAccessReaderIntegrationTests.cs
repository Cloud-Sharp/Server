using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Infrastructure.Tests.Persistence.Repositories.Tags;
using Dapper;
using FluentResults;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Files;

[TestFixture]
[Category("Integration")]
[Category("FileRepositoryContract")]
[NonParallelizable]
public sealed class FileAccessReaderIntegrationTests
{
    private FolderRepositoryTestDatabase? database;

    public enum FileAccessLookup
    {
        PublicId,
        Id,
    }

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        database = new FolderRepositoryTestDatabase("cloudsharp_file_access_tests");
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

    [TestCase(FileAccessLookup.PublicId)]
    [TestCase(FileAccessLookup.Id)]
    public async Task FindAsync_RP_39_DB_01_WithArchivedSpaceAndPurgedFile_ShouldReturnSingleStatementSnapshot(
        FileAccessLookup lookup)
    {
        var mountId = database!.MountId;
        var root = await database.InsertFolderAsync(mountId, null, "Root");
        var parent = await database.InsertFolderAsync(
            mountId, root.Id, "Trashing parent", status: ContentLifecycleStatus.Trashing);
        var seeded = await database.InsertFileAsync(
            mountId,
            parent.Id,
            "Purged file",
            status: ContentLifecycleStatus.Purged,
            version: 9,
            scanStatus: FileScanStatus.Malicious,
            storageProvider: "s3",
            sizeBytes: 8192,
            mimeType: "application/pdf",
            sha256Checksum: new string('c', 64),
            trashOperationId: 88);
        await ArchiveMountAndSpaceAsync(mountId, FolderRepositoryTestDatabase.SpaceId);
        await using var independent = await database.OpenConnectionAsync();
        var fileRows = await FileRepositoryAssertions.ReadRowsAsync(independent, seeded.Id);
        var ancestorRows = await FileRepositoryAssertions.ReadEntriesAsync(independent, [parent.Id, root.Id]);
        await using var scope = database.CreateScope();
        Assert.That(scope.Context.Database.CurrentTransaction, Is.Null);
        using var recorder = new NpgsqlCommandRecorder();
        recorder.Clear();

        var result = await FindAsync(scope, mountId, seeded, lookup);

        var snapshot = FolderRepositoryAssertions.RequireSuccess(result);
        Assert.That(snapshot, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(snapshot!.File.LifecycleStatus, Is.EqualTo(ContentLifecycleStatus.Purged));
            Assert.That(snapshot.SpaceStatus, Is.EqualTo(SpaceStatus.Archived));
            Assert.That(snapshot.MountStatus, Is.EqualTo(MountStatus.Archived));
            Assert.That(snapshot.Ancestors.Select(ancestor => ancestor.Id), Is.EqualTo(new[] { parent.Id, root.Id }));
            Assert.That(recorder.Statements, Has.Count.EqualTo(1));
            Assert.That(recorder.Queries, Has.Count.EqualTo(1));
        });
        FileRepositoryAssertions.AssertMatchesRow(snapshot!.File, fileRows);
        AssertAncestor(snapshot.Ancestors[0], ancestorRows.Single(row => row.Id == parent.Id));
        AssertAncestor(snapshot.Ancestors[1], ancestorRows.Single(row => row.Id == root.Id));
        var statement = recorder.Statements.Single().ToLowerInvariant();
        Assert.Multiple(() =>
        {
            Assert.That(statement, Does.Contain("directory_entries"));
            Assert.That(statement, Does.Contain("files"));
            Assert.That(statement, Does.Contain("mounts"));
            Assert.That(statement, Does.Contain("spaces"));
        });
    }

    [TestCase(FileAccessLookup.PublicId)]
    [TestCase(FileAccessLookup.Id)]
    public async Task FindAsync_RP_39_DB_02_WithRootFile_ShouldReturnEmptyAncestors(FileAccessLookup lookup)
    {
        var seeded = await database!.InsertFileAsync(database.MountId, null, "Root file");
        await using var scope = database.CreateScope();

        var result = await FindAsync(scope, database.MountId, seeded, lookup);

        var snapshot = FolderRepositoryAssertions.RequireSuccess(result);
        Assert.That(snapshot, Is.Not.Null);
        Assert.That(snapshot!.Ancestors, Is.Empty);
    }

    [Test]
    public async Task FindAsync_RP_39_DB_03_WithMissingForeignMountOrFolderIds_ShouldReturnSuccessNull()
    {
        var mountId = database!.MountId;
        var folder = await database.InsertFolderAsync(mountId, null, "Folder");
        var foreignFile = await database.InsertFileAsync(database.OtherMountId, null, "Foreign file");
        var missingId = Math.Max(folder.Id, foreignFile.Id) + 1000;
        await using var scope = database.CreateScope();

        var results = new[]
        {
            await scope.FileAccess.FindByPublicIdAsync(mountId, Guid.CreateVersion7()),
            await scope.FileAccess.FindByPublicIdAsync(mountId, foreignFile.PublicId!.Value),
            await scope.FileAccess.FindByPublicIdAsync(mountId, folder.PublicId!.Value),
            await scope.FileAccess.FindByIdAsync(missingId),
            await scope.FileAccess.FindByIdAsync(folder.Id),
        };

        Assert.That(results, Has.Length.EqualTo(5));
        foreach (var result in results)
        {
            Assert.Multiple(() =>
            {
                FolderRepositoryAssertions.AssertSuccess(result);
                Assert.That(result.Value, Is.Null);
            });
        }
    }

    [TestCase(FileAccessLookup.PublicId)]
    [TestCase(FileAccessLookup.Id)]
    public async Task FindAsync_RP_39_DB_04_WithHundredFolderAncestors_ShouldReturnEveryAncestorInOrder(
        FileAccessLookup lookup)
    {
        var mountId = database!.MountId;
        var chain = await database.InsertFolderChainAsync(mountId, null, 100);
        var seeded = await database.InsertFileAsync(mountId, chain[^1].Id, "Leaf file");
        await using var independent = await database.OpenConnectionAsync();
        var rows = await FileRepositoryAssertions.ReadEntriesAsync(independent, chain.Select(entry => entry.Id));
        await using var scope = database.CreateScope();

        var result = await FindAsync(scope, mountId, seeded, lookup);

        var snapshot = FolderRepositoryAssertions.RequireSuccess(result);
        Assert.That(snapshot, Is.Not.Null);
        Assert.That(snapshot!.Ancestors, Has.Count.EqualTo(100));
        for (var index = 0; index < snapshot.Ancestors.Count; index++)
        {
            var expected = chain[^(index + 1)];
            var row = rows.Single(candidate => candidate.Id == expected.Id);
            AssertAncestor(snapshot.Ancestors[index], row);
        }
    }

    [TestCase(BrokenChainShape.HundredAndOne, FileAccessLookup.PublicId)]
    [TestCase(BrokenChainShape.HundredAndOne, FileAccessLookup.Id)]
    [TestCase(BrokenChainShape.Cycle, FileAccessLookup.PublicId)]
    [TestCase(BrokenChainShape.Cycle, FileAccessLookup.Id)]
    public async Task FindAsync_RP_39_DB_05_WithBrokenAncestorChain_ShouldThrowWithinTimeLimit(
        BrokenChainShape shape,
        FileAccessLookup lookup)
    {
        var seeded = await SeedBrokenChainAsync(shape);
        await using var scope = database!.CreateScope();
        using var timeLimit = new CancellationTokenSource(FolderRepositoryTestDatabase.Timeout);

        Assert.ThrowsAsync<InvalidOperationException>(() =>
            FindAsync(scope, database.MountId, seeded, lookup, timeLimit.Token)
                .WaitAsync(FolderRepositoryTestDatabase.Timeout));
    }

    [TestCase(FileAccessLookup.PublicId)]
    [TestCase(FileAccessLookup.Id)]
    public async Task FindAsync_RP_39_DB_06_AfterCompetingCommit_ShouldReturnFreshAncestorAndScanState(
        FileAccessLookup lookup)
    {
        var mountId = database!.MountId;
        var parent = await database.InsertFolderAsync(mountId, null, "Parent");
        var seeded = await database.InsertFileAsync(
            mountId, parent.Id, "File", scanStatus: FileScanStatus.Pending);
        await using var scope = database.CreateScope();
        Assert.That(scope.Context.Database.CurrentTransaction, Is.Null);
        var first = FolderRepositoryAssertions.RequireSuccess(await FindAsync(scope, mountId, seeded, lookup));
        var committedAt = FolderRepositoryTestDatabase.UpdatedAt.AddMinutes(1);
        await using (var competitor = await database.OpenConnectionAsync())
        await using (var transaction = await competitor.BeginTransactionAsync())
        {
            await competitor.ExecuteAsync("""
                UPDATE directory_entries
                SET lifecycle_status = 'TRASHING'::content_lifecycle_status_t,
                    version = version + 1, updated_at = @CommittedAt
                WHERE id = @ParentId
                """, new { ParentId = parent.Id, CommittedAt = committedAt }, transaction);
            await competitor.ExecuteAsync("""
                UPDATE directory_entries
                SET version = version + 1, updated_at = @CommittedAt
                WHERE id = @FileId
                """, new { FileId = seeded.Id, CommittedAt = committedAt }, transaction);
            await competitor.ExecuteAsync("""
                UPDATE files
                SET scan_status = 'MALICIOUS'::file_scan_status_t
                WHERE id = @FileId
                """, new { FileId = seeded.Id }, transaction);
            await transaction.CommitAsync();
        }

        var second = FolderRepositoryAssertions.RequireSuccess(await FindAsync(scope, mountId, seeded, lookup));

        Assert.Multiple(() =>
        {
            Assert.That(first, Is.Not.Null);
            Assert.That(second, Is.Not.Null);
            Assert.That(first!.Ancestors.Single().Status, Is.EqualTo(ContentLifecycleStatus.Active));
            Assert.That(first.File.ScanStatus, Is.EqualTo(FileScanStatus.Pending));
            Assert.That(second!.Ancestors.Single().Status, Is.EqualTo(ContentLifecycleStatus.Trashing));
            Assert.That(second.File.ScanStatus, Is.EqualTo(FileScanStatus.Malicious));
            Assert.That(second.File, Is.Not.SameAs(first.File));
        });
    }

    [Test]
    [Property("CaseId", "RP-39-DB-07")]
    public async Task FindByIdForUpdateAsync_ShouldReadTheWinningCommitAndProtectFileAndSpace()
    {
        var file = await database!.InsertFileAsync(database.MountId, null, "image", version: 1);
        await using var scope = database.CreateScope();
        Assert.ThrowsAsync<InvalidOperationException>(() => scope.FileAccess.FindByIdForUpdateAsync(file.Id));
        await using var writer = await database.OpenConnectionAsync();
        await using var transaction = await writer.BeginTransactionAsync();
        await writer.ExecuteAsync("""
            UPDATE directory_entries SET version = 2 WHERE id = @Id;
            UPDATE files SET scan_status = 'PASSED' WHERE id = @Id;
            """, new { file.Id }, transaction);

        await using var observer = await database.OpenConnectionAsync();
        await using var waiter = await TagRepositoryLocking.StartWaiterAsync(
            scope, ct => scope.FileAccess.FindByIdForUpdateAsync(file.Id, ct));
        await TagRepositoryLocking.WaitUntilBlockedByAsync(observer, waiter, writer.ProcessID);
        await transaction.CommitAsync();

        var snapshot = FolderRepositoryAssertions.RequireSuccess(
            await waiter.Call.WaitAsync(FolderRepositoryTestDatabase.Timeout));
        Assert.That((snapshot!.File.Version, snapshot.File.ScanStatus), Is.EqualTo((2L, FileScanStatus.Passed)));
        Assert.That(await observer.QueryAsync<long>(
            "SELECT id FROM directory_entries WHERE id = @Id FOR NO KEY UPDATE SKIP LOCKED", new { file.Id }), Is.Empty);
        Assert.That(await observer.QueryAsync<long>(
            "SELECT id FROM spaces WHERE id = @SpaceId FOR NO KEY UPDATE SKIP LOCKED", new { snapshot.File.SpaceId }), Is.Empty);
        await waiter.CommitAsync();
    }

    private static Task<Result<FileAccessReadSnapshot?>> FindAsync(
        FolderRepositoryScope scope,
        long mountId,
        SeededEntry file,
        FileAccessLookup lookup,
        CancellationToken cancellationToken = default) => lookup switch
    {
        FileAccessLookup.PublicId => scope.FileAccess.FindByPublicIdAsync(
            mountId, file.PublicId!.Value, cancellationToken),
        FileAccessLookup.Id => scope.FileAccess.FindByIdAsync(file.Id, cancellationToken),
        _ => throw new ArgumentOutOfRangeException(nameof(lookup)),
    };

    private static void AssertAncestor(
        CloudSharp.Core.Abstractions.Persistence.Folders.FolderAncestor ancestor,
        FileEntryRow row) => Assert.Multiple(() =>
    {
        Assert.That(ancestor.Id, Is.EqualTo(row.Id));
        Assert.That(ancestor.PublicId, Is.EqualTo(row.PublicId));
        Assert.That(ancestor.Name, Is.EqualTo(row.Name));
        Assert.That(FolderRepositoryTestDatabase.ToLabel(ancestor.Status), Is.EqualTo(row.LifecycleStatus));
    });

    private async Task<SeededEntry> SeedBrokenChainAsync(BrokenChainShape shape)
    {
        var mountId = database!.MountId;
        var brokenFolderId = await database.InsertBrokenChainAsync(shape, mountId);
        return await database.InsertFileAsync(mountId, brokenFolderId, "File below broken chain");
    }

    private async Task ArchiveMountAndSpaceAsync(long mountId, long spaceId)
    {
        var archivedAt = FolderRepositoryTestDatabase.UpdatedAt.AddMinutes(1);
        await using var sql = await database!.OpenConnectionAsync();
        await using var transaction = await sql.BeginTransactionAsync();
        await sql.ExecuteAsync("""
            UPDATE mounts
            SET status = 'ARCHIVED'::mount_status_t, archived_at = @ArchivedAt,
                version = version + 1, updated_at = @ArchivedAt
            WHERE id = @MountId
            """, new { MountId = mountId, ArchivedAt = archivedAt }, transaction);
        await sql.ExecuteAsync("""
            UPDATE spaces
            SET status = 'ARCHIVED'::space_status_t, archived_at = @ArchivedAt,
                version = version + 1, updated_at = @ArchivedAt
            WHERE id = @SpaceId
            """, new { SpaceId = spaceId, ArchivedAt = archivedAt }, transaction);
        await transaction.CommitAsync();
    }
}
