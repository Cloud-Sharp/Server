using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Infrastructure.Persistence.Repositories;
using Dapper;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Files;

[TestFixture]
[Explicit]
[Category("Integration")]
[Category("FileRepositoryContract")]
[NonParallelizable]
public sealed class AdminFileReaderIntegrationTests
{
    private FolderRepositoryTestDatabase? database;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        FileRepositoryContractGate.EnsureEnabled();
        database = new FolderRepositoryTestDatabase("cloudsharp_admin_file_reader_tests");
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
    public async Task FindByPublicIdAsync_RP_42_DB_01_AcrossSpacesAndMounts_ShouldReturnLocationPublicIds()
    {
        var parent = await database!.InsertFolderAsync(database.MountId, null, "Parent");
        var releasedAt = FolderRepositoryTestDatabase.CreatedAt.AddMinutes(30);
        var released = await database.InsertFileAsync(
            database.MountId,
            parent.Id,
            "Released malicious",
            version: 5,
            scanStatus: FileScanStatus.Malicious,
            malwareReleasedAt: releasedAt);
        await ArchiveAsync(FolderRepositoryTestDatabase.OtherSpaceId, database.ForeignMountId);
        var unreleased = await database.InsertFileAsync(
            database.ForeignMountId,
            null,
            "Archived location malicious",
            version: 7,
            scanStatus: FileScanStatus.Malicious);
        await using var sql = await database.OpenConnectionAsync();
        var releasedRows = await FileRepositoryAssertions.ReadRowsAsync(sql, released.Id);
        var unreleasedRows = await FileRepositoryAssertions.ReadRowsAsync(sql, unreleased.Id);
        var releasedLocation = await ReadLocationAsync(sql, database.MountId);
        var unreleasedLocation = await ReadLocationAsync(sql, database.ForeignMountId);
        await using var scope = database.CreateScope();
        using var recorder = new NpgsqlCommandRecorder();

        var releasedSnapshot = FolderRepositoryAssertions.RequireSuccess(
            await scope.AdminFiles.FindByPublicIdAsync(released.PublicId!.Value));
        var unreleasedSnapshot = FolderRepositoryAssertions.RequireSuccess(
            await scope.AdminFiles.FindByPublicIdAsync(unreleased.PublicId!.Value));

        Assert.Multiple(() =>
        {
            Assert.That(releasedSnapshot, Is.Not.Null);
            Assert.That(unreleasedSnapshot, Is.Not.Null);
            Assert.That(releasedSnapshot!.SpacePublicId, Is.EqualTo(releasedLocation.SpacePublicId));
            Assert.That(releasedSnapshot.MountPublicId, Is.EqualTo(releasedLocation.MountPublicId));
            Assert.That(releasedSnapshot.ParentFolderPublicId, Is.EqualTo(parent.PublicId));
            Assert.That(unreleasedSnapshot!.SpacePublicId, Is.EqualTo(unreleasedLocation.SpacePublicId));
            Assert.That(unreleasedSnapshot.MountPublicId, Is.EqualTo(unreleasedLocation.MountPublicId));
            Assert.That(unreleasedSnapshot.ParentFolderPublicId, Is.Null);
            Assert.That(recorder.Queries, Has.Count.EqualTo(2));
            Assert.That(scope.Context.ChangeTracker.Entries(), Is.Empty);
        });
        FileRepositoryAssertions.AssertMatchesRow(releasedSnapshot!.File, releasedRows);
        FileRepositoryAssertions.AssertMatchesRow(unreleasedSnapshot!.File, unreleasedRows);
    }

    [Test]
    public async Task FindByPublicIdAsync_RP_42_DB_02_WithPurgingAndPurgedFiles_ShouldPreserveLifecycle()
    {
        var purging = await database!.InsertFileAsync(
            database.MountId,
            null,
            "Purging file",
            status: ContentLifecycleStatus.Purging,
            scanStatus: FileScanStatus.Malicious);
        var purged = await database.InsertFileAsync(
            database.MountId,
            null,
            "Purged file",
            status: ContentLifecycleStatus.Purged,
            scanStatus: FileScanStatus.Malicious);
        await using var scope = database.CreateScope();

        var purgingSnapshot = FolderRepositoryAssertions.RequireSuccess(
            await scope.AdminFiles.FindByPublicIdAsync(purging.PublicId!.Value));
        var purgedSnapshot = FolderRepositoryAssertions.RequireSuccess(
            await scope.AdminFiles.FindByPublicIdAsync(purged.PublicId!.Value));

        Assert.Multiple(() =>
        {
            Assert.That(purgingSnapshot, Is.Not.Null);
            Assert.That(purgedSnapshot, Is.Not.Null);
        });
        await using var sql = await database.OpenConnectionAsync();
        FileRepositoryAssertions.AssertMatchesRow(
            purgingSnapshot!.File, await FileRepositoryAssertions.ReadRowsAsync(sql, purging.Id));
        FileRepositoryAssertions.AssertMatchesRow(
            purgedSnapshot!.File, await FileRepositoryAssertions.ReadRowsAsync(sql, purged.Id));
    }

    [Test]
    public async Task FindByPublicIdAsync_RP_42_DB_03_WithMissingOrFolderPublicId_ShouldReturnSuccessNull()
    {
        var folder = await database!.InsertFolderAsync(database.MountId, null, "Folder");
        await using var scope = database.CreateScope();

        var missing = await scope.AdminFiles.FindByPublicIdAsync(Guid.CreateVersion7());
        var folderResult = await scope.AdminFiles.FindByPublicIdAsync(folder.PublicId!.Value);

        foreach (var result in new[] { missing, folderResult })
        {
            FolderRepositoryAssertions.AssertSuccess(result);
            Assert.That(result.Value, Is.Null);
        }
    }

    [Test]
    public async Task ReadAsync_RP_43_DB_01_WithScanAndReleaseFilters_ShouldReturnMatchingFilesAcrossSpaces()
    {
        var createdAt = FolderRepositoryTestDatabase.CreatedAt;
        var released = await database!.InsertFileAsync(
            database.ForeignMountId,
            null,
            "Released malicious",
            status: ContentLifecycleStatus.Trashed,
            scanStatus: FileScanStatus.Malicious,
            sizeBytes: 101,
            malwareReleasedAt: createdAt.AddMinutes(30),
            createdAt: createdAt.AddMinutes(1));
        var unreleased = await database.InsertFileAsync(
            database.MountId,
            null,
            "Unreleased malicious",
            scanStatus: FileScanStatus.Malicious,
            sizeBytes: 202,
            createdAt: createdAt.AddMinutes(2));
        var passed = await database.InsertFileAsync(
            database.OtherMountId,
            null,
            "Passed file",
            scanStatus: FileScanStatus.Passed,
            sizeBytes: 303,
            createdAt: createdAt.AddMinutes(3));
        await database.InsertFileAsync(
            database.OtherMountId,
            null,
            "Purging malicious",
            status: ContentLifecycleStatus.Purging,
            scanStatus: FileScanStatus.Malicious,
            createdAt: createdAt.AddMinutes(4));
        await database.InsertFileAsync(
            database.OtherMountId,
            null,
            "Purged malicious",
            status: ContentLifecycleStatus.Purged,
            scanStatus: FileScanStatus.Malicious,
            createdAt: createdAt.AddMinutes(5));
        await using var scope = database.CreateScope();

        var allMalicious = FolderRepositoryAssertions.RequireSuccess(
            await scope.AdminFiles.ReadAsync(FileScanStatus.Malicious, null, null, 50));
        var releasedOnly = FolderRepositoryAssertions.RequireSuccess(
            await scope.AdminFiles.ReadAsync(FileScanStatus.Malicious, true, null, 50));
        var unreleasedOnly = FolderRepositoryAssertions.RequireSuccess(
            await scope.AdminFiles.ReadAsync(FileScanStatus.Malicious, false, null, 50));
        var passedOnly = FolderRepositoryAssertions.RequireSuccess(
            await scope.AdminFiles.ReadAsync(FileScanStatus.Passed, null, null, 50));

        Assert.Multiple(() =>
        {
            Assert.That(allMalicious.Items.Select(item => item.FilePublicId), Is.EqualTo(new[]
            {
                unreleased.PublicId!.Value,
                released.PublicId!.Value,
            }));
            Assert.That(releasedOnly.Items.Select(item => item.FilePublicId), Is.EqualTo(new[] { released.PublicId!.Value }));
            Assert.That(unreleasedOnly.Items.Select(item => item.FilePublicId), Is.EqualTo(new[] { unreleased.PublicId!.Value }));
            Assert.That(passedOnly.Items.Select(item => item.FilePublicId), Is.EqualTo(new[] { passed.PublicId!.Value }));
            Assert.That(allMalicious.NextCursor, Is.Null);
            Assert.That(scope.Context.ChangeTracker.Entries(), Is.Empty);
        });
        await AssertListItemMatchesStoredAsync(
            allMalicious.Items.Single(item => item.FilePublicId == released.PublicId), released, database.ForeignMountId);
        await AssertListItemMatchesStoredAsync(
            allMalicious.Items.Single(item => item.FilePublicId == unreleased.PublicId), unreleased, database.MountId);
        await AssertListItemMatchesStoredAsync(passedOnly.Items.Single(), passed, database.OtherMountId);
    }

    [Test]
    public async Task ReadAsync_RP_43_DB_02_WithEqualCreatedAtAndInvalidCursors_ShouldPageDeterministically()
    {
        var createdAt = FolderRepositoryTestDatabase.CreatedAt;
        var tiedAt = createdAt.AddHours(1);
        var newest = await database!.InsertFileAsync(
            database.MountId, null, "Newest", scanStatus: FileScanStatus.Malicious, createdAt: tiedAt.AddMinutes(1));
        var firstPublicId = Guid.Parse("00000000-0000-7000-8000-000000000001");
        var secondPublicId = Guid.Parse("00000000-0000-7000-8000-000000000002");
        var thirdPublicId = Guid.Parse("00000000-0000-7000-8000-000000000003");
        await database.InsertFileAsync(
            database.MountId, null, "F2", scanStatus: FileScanStatus.Malicious,
            createdAt: tiedAt, publicId: secondPublicId);
        await database.InsertFileAsync(
            database.MountId, null, "F1", scanStatus: FileScanStatus.Malicious,
            createdAt: tiedAt, publicId: firstPublicId);
        await database.InsertFileAsync(
            database.MountId, null, "F3", scanStatus: FileScanStatus.Malicious,
            createdAt: tiedAt, publicId: thirdPublicId);
        var oldest = await database.InsertFileAsync(
            database.MountId, null, "Oldest", scanStatus: FileScanStatus.Malicious, createdAt: tiedAt.AddMinutes(-1));
        await using var scope = database.CreateScope();

        var first = FolderRepositoryAssertions.RequireSuccess(
            await scope.AdminFiles.ReadAsync(FileScanStatus.Malicious, null, null, 2));
        var second = FolderRepositoryAssertions.RequireSuccess(
            await scope.AdminFiles.ReadAsync(FileScanStatus.Malicious, null, first.NextCursor, 2));
        var third = FolderRepositoryAssertions.RequireSuccess(
            await scope.AdminFiles.ReadAsync(FileScanStatus.Malicious, null, second.NextCursor, 2));

        Assert.Multiple(() =>
        {
            Assert.That(first.Items.Select(item => item.FilePublicId), Is.EqualTo(new[]
            {
                newest.PublicId!.Value,
                thirdPublicId,
            }));
            Assert.That(second.Items.Select(item => item.FilePublicId), Is.EqualTo(new[]
            {
                secondPublicId,
                firstPublicId,
            }));
            Assert.That(third.Items.Select(item => item.FilePublicId), Is.EqualTo(new[] { oldest.PublicId!.Value }));
            Assert.That(first.NextCursor, Is.EqualTo(KeysetCursor.Issue(thirdPublicId, tiedAt)));
            Assert.That(second.NextCursor, Is.EqualTo(KeysetCursor.Issue(firstPublicId, tiedAt)));
            Assert.That(third.NextCursor, Is.Null);
        });

        var malformed = await scope.AdminFiles.ReadAsync(FileScanStatus.Malicious, null, "not-a-cursor", 2);
        var missingTimestamp = await scope.AdminFiles.ReadAsync(
            FileScanStatus.Malicious, null, KeysetCursor.Issue(Guid.CreateVersion7()), 2);
        FolderRepositoryAssertions.AssertErrorCode(malformed, ErrorCodes.Common.CursorInvalid);
        FolderRepositoryAssertions.AssertErrorCode(missingTimestamp, ErrorCodes.Common.CursorInvalid);
    }

    [Test]
    public async Task ReadAsync_RP_43_DB_03_AfterBoundaryFileIsDeleted_ShouldContinueFromStoredPosition()
    {
        var createdAt = FolderRepositoryTestDatabase.CreatedAt;
        var newest = await database!.InsertFileAsync(
            database.MountId, null, "Newest", scanStatus: FileScanStatus.Malicious, createdAt: createdAt.AddMinutes(2));
        var oldest = await database.InsertFileAsync(
            database.MountId, null, "Oldest", scanStatus: FileScanStatus.Malicious, createdAt: createdAt.AddMinutes(1));
        await using var scope = database.CreateScope();
        var first = FolderRepositoryAssertions.RequireSuccess(
            await scope.AdminFiles.ReadAsync(FileScanStatus.Malicious, null, null, 1));
        Assert.Multiple(() =>
        {
            Assert.That(first.Items.Single().FilePublicId, Is.EqualTo(newest.PublicId));
            Assert.That(first.NextCursor, Is.Not.Null);
        });
        await using (var sql = await database.OpenConnectionAsync())
        await using (var transaction = await sql.BeginTransactionAsync())
        {
            await sql.ExecuteAsync("DELETE FROM files WHERE id = @Id", new { newest.Id }, transaction);
            await sql.ExecuteAsync("DELETE FROM directory_entries WHERE id = @Id", new { newest.Id }, transaction);
            await transaction.CommitAsync();
        }

        var next = FolderRepositoryAssertions.RequireSuccess(
            await scope.AdminFiles.ReadAsync(FileScanStatus.Malicious, null, first.NextCursor, 1));

        Assert.Multiple(() =>
        {
            Assert.That(next.Items.Select(item => item.FilePublicId), Is.EqualTo(new[] { oldest.PublicId!.Value }));
            Assert.That(next.NextCursor, Is.Null);
        });
    }

    [TestCase("DELETING")]
    [TestCase("DELETED")]
    public async Task ReadAsync_RP_43_DB_04_WithDeletingOrDeletedSpace_ShouldExcludeItsFilesBeforePaging(
        string spaceStatus)
    {
        var createdAt = FolderRepositoryTestDatabase.CreatedAt;
        var newest = await database!.InsertFileAsync(
            database.MountId, null, "Newest", scanStatus: FileScanStatus.Malicious, createdAt: createdAt.AddMinutes(3));
        var hidden = await database.InsertFileAsync(
            database.ForeignMountId, null, "Hidden", scanStatus: FileScanStatus.Malicious, createdAt: createdAt.AddMinutes(2));
        var oldest = await database.InsertFileAsync(
            database.MountId, null, "Oldest visible", scanStatus: FileScanStatus.Malicious, createdAt: createdAt.AddMinutes(1));
        await database.InsertFileAsync(
            database.ForeignMountId, null, "Hidden tail", scanStatus: FileScanStatus.Malicious, createdAt: createdAt);
        await ArchiveAsync(FolderRepositoryTestDatabase.SpaceId, database.MountId);
        await using var sql = await database.OpenConnectionAsync();
        await sql.ExecuteAsync("""
            UPDATE spaces
            SET status = @Status::space_status_t, deleting_at = @ChangedAt,
                deleted_at = CASE WHEN @Status = 'DELETED' THEN @ChangedAt END, updated_at = @ChangedAt
            WHERE id = @SpaceId
            """, new
            {
                Status = spaceStatus,
                ChangedAt = FolderRepositoryTestDatabase.UpdatedAt,
                SpaceId = FolderRepositoryTestDatabase.OtherSpaceId,
            });
        await using var scope = database.CreateScope();

        var first = FolderRepositoryAssertions.RequireSuccess(
            await scope.AdminFiles.ReadAsync(FileScanStatus.Malicious, null, null, 1));
        var last = FolderRepositoryAssertions.RequireSuccess(
            await scope.AdminFiles.ReadAsync(FileScanStatus.Malicious, null, first.NextCursor, 1));
        var detail = FolderRepositoryAssertions.RequireSuccess(
            await scope.AdminFiles.FindByPublicIdAsync(hidden.PublicId!.Value));

        Assert.Multiple(() =>
        {
            Assert.That(first.Items.Single().FilePublicId, Is.EqualTo(newest.PublicId));
            Assert.That(first.NextCursor, Is.EqualTo(KeysetCursor.Issue(newest.PublicId!.Value, createdAt.AddMinutes(3))));
            Assert.That(last.Items.Single().FilePublicId, Is.EqualTo(oldest.PublicId));
            Assert.That(last.NextCursor, Is.Null);
            Assert.That(detail?.File.PublicId, Is.EqualTo(hidden.PublicId));
        });
    }

    private async Task ArchiveAsync(long spaceId, long mountId)
    {
        await using var sql = await database!.OpenConnectionAsync();
        await sql.ExecuteAsync("""
            UPDATE spaces SET status = 'ARCHIVED', archived_at = @ArchivedAt WHERE id = @SpaceId;
            UPDATE mounts SET status = 'ARCHIVED', archived_at = @ArchivedAt WHERE id = @MountId;
            """, new
            {
                SpaceId = spaceId,
                MountId = mountId,
                ArchivedAt = FolderRepositoryTestDatabase.UpdatedAt,
            });
    }

    private async Task AssertListItemMatchesStoredAsync(AdminFileReadItem item, SeededEntry seeded, long mountId)
    {
        await using var sql = await database!.OpenConnectionAsync();
        var rows = await FileRepositoryAssertions.ReadRowsAsync(sql, seeded.Id);
        var location = await ReadLocationAsync(sql, mountId);
        Assert.Multiple(() =>
        {
            Assert.That(item.FilePublicId, Is.EqualTo(rows.Entry.PublicId));
            Assert.That(item.SpacePublicId, Is.EqualTo(location.SpacePublicId));
            Assert.That(item.MountPublicId, Is.EqualTo(location.MountPublicId));
            Assert.That(item.Name, Is.EqualTo(rows.Entry.Name));
            Assert.That(item.SizeBytes, Is.EqualTo(rows.Storage.SizeBytes));
            Assert.That(FolderRepositoryTestDatabase.ToLabel(item.LifecycleStatus), Is.EqualTo(rows.Entry.LifecycleStatus));
            Assert.That(FolderRepositoryTestDatabase.ToLabel(item.ScanStatus), Is.EqualTo(rows.Storage.ScanStatus));
            Assert.That(item.MalwareReleasedAt, Is.EqualTo(rows.Storage.MalwareReleasedAt));
            Assert.That(item.CreatedAt, Is.EqualTo(rows.Entry.CreatedAt));
        });
    }

    private static async Task<(Guid SpacePublicId, Guid MountPublicId)> ReadLocationAsync(
        Npgsql.NpgsqlConnection sql,
        long mountId) =>
        await sql.QuerySingleAsync<(Guid SpacePublicId, Guid MountPublicId)>("""
            SELECT space.public_id AS SpacePublicId, mount.public_id AS MountPublicId
            FROM mounts AS mount
            JOIN spaces AS space ON space.id = mount.space_id
            WHERE mount.id = @MountId
            """, new { MountId = mountId });
}
