using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Files;
using Dapper;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Files;

[TestFixture]
[Explicit]
[Category("Integration")]
[Category("FileRepositoryContract")]
[NonParallelizable]
public sealed class FileReaderIntegrationTests
{
    private FolderRepositoryTestDatabase? database;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        FileRepositoryContractGate.EnsureEnabled();
        database = new FolderRepositoryTestDatabase("cloudsharp_file_reader_tests");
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

    [TestCase(ContentLifecycleStatus.Purging)]
    [TestCase(ContentLifecycleStatus.Purged)]
    public async Task ReadAsync_RP_36_DB_01_WithCompleteStoredMetadata_ShouldRestoreEveryField(
        ContentLifecycleStatus lifecycleStatus)
    {
        var mountId = database!.MountId;
        var parent = await database.InsertFolderAsync(mountId, null, "Parent folder");
        var releasedAt = FolderRepositoryTestDatabase.CreatedAt.AddMinutes(30);
        var seeded = await database.InsertFileAsync(
            mountId,
            parent.Id,
            "Report-final.pdf",
            "REPORT-FINAL-2026",
            lifecycleStatus,
            version: 5,
            scanStatus: FileScanStatus.Malicious,
            storageProvider: "s3",
            sizeBytes: 123456,
            mimeType: "application/pdf",
            sha256Checksum: new string('a', 64),
            malwareReleasedAt: releasedAt,
            trashOperationId: 77);
        await using var sql = await database.OpenConnectionAsync();
        var rows = await FileRepositoryAssertions.ReadRowsAsync(sql, seeded.Id);
        await using var scope = database.CreateScope();
        Assert.That(scope.Context.Database.CurrentTransaction, Is.Null);

        var snapshot = FolderRepositoryAssertions.RequireSuccess(
            await scope.FileReader.ReadAsync(mountId, seeded.PublicId!.Value));

        Assert.That(snapshot, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(snapshot!.File.ParentFolderId, Is.EqualTo(parent.Id));
            Assert.That(snapshot.ParentFolderPublicId, Is.EqualTo(parent.PublicId));
            Assert.That(snapshot.File.MalwareReleasedAt, Is.EqualTo(releasedAt));
        });
        FileRepositoryAssertions.AssertMatchesRow(snapshot!.File, rows);
    }

    [Test]
    public async Task ReadAsync_RP_36_DB_02_WithRootSkippedFileAndNullMetadata_ShouldRestoreNulls()
    {
        var seeded = await database!.InsertFileAsync(
            database.MountId,
            null,
            "Skipped.bin",
            scanStatus: FileScanStatus.Skipped,
            mimeType: null,
            sha256Checksum: null);
        await using var scope = database.CreateScope();

        var snapshot = FolderRepositoryAssertions.RequireSuccess(
            await scope.FileReader.ReadAsync(database.MountId, seeded.PublicId!.Value));

        Assert.That(snapshot, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(snapshot!.File.ParentFolderId, Is.Null);
            Assert.That(snapshot.ParentFolderPublicId, Is.Null);
            Assert.That(snapshot.File.MimeType, Is.Null);
            Assert.That(snapshot.File.Sha256Checksum, Is.Null);
            Assert.That(snapshot.File.MalwareReleasedAt, Is.Null);
            Assert.That(snapshot.File.ScanStatus, Is.EqualTo(FileScanStatus.Skipped));
        });
    }

    [Test]
    public async Task ReadAsync_RP_36_DB_03_WithMissingForeignMountOrFolderPublicId_ShouldReturnSuccessNull()
    {
        var mountId = database!.MountId;
        var folder = await database.InsertFolderAsync(mountId, null, "Folder");
        var foreignFile = await database.InsertFileAsync(database.OtherMountId, null, "Foreign file");
        await using var scope = database.CreateScope();

        var results = new[]
        {
            await scope.FileReader.ReadAsync(mountId, Guid.CreateVersion7()),
            await scope.FileReader.ReadAsync(mountId, foreignFile.PublicId!.Value),
            await scope.FileReader.ReadAsync(mountId, folder.PublicId!.Value),
        };

        Assert.That(results, Has.Length.EqualTo(3));
        foreach (var result in results)
        {
            Assert.Multiple(() =>
            {
                FolderRepositoryAssertions.AssertSuccess(result);
                Assert.That(result.Value, Is.Null);
            });
        }
    }

    [Test]
    public async Task ReadAsync_RP_36_DB_04_AfterCompetingCommit_ShouldReturnFreshIndependentSnapshot()
    {
        var mountId = database!.MountId;
        var seeded = await database.InsertFileAsync(mountId, null, "Original", version: 5);
        await using var scope = database.CreateScope();
        var first = FolderRepositoryAssertions.RequireSuccess(
            await scope.FileReader.ReadAsync(mountId, seeded.PublicId!.Value));
        var committedAt = FolderRepositoryTestDatabase.UpdatedAt.AddMinutes(1);
        await using (var competitor = await database.OpenConnectionAsync())
        {
            await competitor.ExecuteAsync("""
                UPDATE directory_entries
                SET name = 'Competing name', normalized_name = 'COMPETING-2026',
                    updated_at = @UpdatedAt, version = 6
                WHERE id = @Id
                """, new { Id = seeded.Id, UpdatedAt = committedAt });
        }

        var second = FolderRepositoryAssertions.RequireSuccess(
            await scope.FileReader.ReadAsync(mountId, seeded.PublicId!.Value));

        Assert.Multiple(() =>
        {
            Assert.That(first, Is.Not.Null);
            Assert.That(second, Is.Not.Null);
            Assert.That(first!.File.Name, Is.EqualTo("Original"));
            Assert.That(first.File.NormalizedName, Is.EqualTo("ORIGINAL"));
            Assert.That(first.File.Version, Is.EqualTo(5));
            Assert.That(second!.File.Name, Is.EqualTo("Competing name"));
            Assert.That(second.File.NormalizedName, Is.EqualTo("COMPETING-2026"));
            Assert.That(second.File.Version, Is.EqualTo(6));
            Assert.That(second.File.UpdatedAt, Is.EqualTo(committedAt));
            Assert.That(second.File, Is.Not.SameAs(first.File));
            Assert.That(scope.Context.ChangeTracker.Entries(), Is.Empty);
        });
    }

    [Test]
    public async Task ReadAsync_RP_36_DB_05_WithBlankStorageObjectKey_ShouldPropagateArgumentException()
    {
        var seeded = await database!.InsertFileAsync(
            database.MountId,
            null,
            "Broken storage row",
            storageObjectKey: string.Empty);
        await using var scope = database.CreateScope();

        Assert.ThrowsAsync<ArgumentException>(
            () => scope.FileReader.ReadAsync(database.MountId, seeded.PublicId!.Value));
    }

    [Test]
    public async Task FindByIdAsync_RP_41_DB_01_AcrossMounts_ShouldRestoreStoredLifecycleState()
    {
        var active = await database!.InsertFileAsync(
            database.MountId,
            null,
            "Active file",
            version: 5,
            scanStatus: FileScanStatus.Passed);
        await using (var sql = await database.OpenConnectionAsync())
        {
            await sql.ExecuteAsync("""
                UPDATE spaces
                SET status = 'ARCHIVED', archived_at = @ArchivedAt
                WHERE id = @SpaceId;
                UPDATE mounts
                SET status = 'ARCHIVED', archived_at = @ArchivedAt
                WHERE id = @MountId;
                """, new
                {
                    SpaceId = FolderRepositoryTestDatabase.OtherSpaceId,
                    MountId = database.ForeignMountId,
                    ArchivedAt = FolderRepositoryTestDatabase.UpdatedAt,
                });
        }

        var purged = await database.InsertFileAsync(
            database.ForeignMountId,
            null,
            "Purged file",
            status: ContentLifecycleStatus.Purged,
            version: 9,
            scanStatus: FileScanStatus.Malicious);
        await using var scope = database.CreateScope();

        var activeResult = await scope.FileReader.FindByIdAsync(active.Id);
        var purgedResult = await scope.FileReader.FindByIdAsync(purged.Id);

        var activeFile = FolderRepositoryAssertions.RequireSuccess(activeResult);
        var purgedFile = FolderRepositoryAssertions.RequireSuccess(purgedResult);
        Assert.Multiple(() =>
        {
            Assert.That(activeFile, Is.Not.Null);
            Assert.That(purgedFile, Is.Not.Null);
            Assert.That(scope.Context.ChangeTracker.Entries(), Is.Empty);
        });
        await using var independent = await database.OpenConnectionAsync();
        FileRepositoryAssertions.AssertMatchesRow(activeFile!, await FileRepositoryAssertions.ReadRowsAsync(independent, active.Id));
        FileRepositoryAssertions.AssertMatchesRow(purgedFile!, await FileRepositoryAssertions.ReadRowsAsync(independent, purged.Id));
    }

    [Test]
    public async Task FindByIdAsync_RP_41_DB_02_WithMissingOrFolderId_ShouldReturnSuccessNull()
    {
        var folder = await database!.InsertFolderAsync(database.MountId, null, "Folder");
        await using var scope = database.CreateScope();

        var missing = await scope.FileReader.FindByIdAsync(long.MaxValue);
        var folderResult = await scope.FileReader.FindByIdAsync(folder.Id);

        foreach (var result in new[] { missing, folderResult })
        {
            FolderRepositoryAssertions.AssertSuccess(result);
            Assert.That(result.Value, Is.Null);
        }
    }
}
