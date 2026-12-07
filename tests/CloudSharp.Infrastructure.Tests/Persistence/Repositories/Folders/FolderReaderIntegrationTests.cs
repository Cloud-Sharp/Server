using CloudSharp.Core.Domain.DirectoryEntries;
using Dapper;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Folders;

/// <summary>RP-30 IFolderReader.ReadAsync의 PostgreSQL 계약이다.</summary>
[TestFixture]
[Category("Integration")]
[Category("FolderRepositoryContract")]
[NonParallelizable]
[Explicit]
public sealed class FolderReaderIntegrationTests
{
    private FolderRepositoryTestDatabase? database;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        database = new FolderRepositoryTestDatabase("cloudsharp_folder_reader_tests");
        await database.StartAsync();
    }

    [SetUp]
    public async Task SetUp()
    {
        await database!.ResetAsync();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        if (database is not null)
        {
            await database.DisposeAsync();
        }
    }

    [Test]
    public async Task ReadAsync_RP_30_DB_01_WithoutTransaction_ShouldReturnIndependentSnapshotsOfStoredRows()
    {
        var mountId = database!.MountId;
        var root = await database.InsertFolderAsync(mountId, null, "Root");
        var child = await database.InsertFolderAsync(mountId, root.Id, "Original Name", "ORIGINAL NAME", version: 7);
        await using var sql = await database.OpenConnectionAsync();
        await using var scope = database.CreateScope();
        Assert.That(scope.Context.Database.CurrentTransaction, Is.Null);

        var rootRow = await FolderRepositoryAssertions.ReadEntryAsync(sql, root.Id);
        var childRow = await FolderRepositoryAssertions.ReadEntryAsync(sql, child.Id);
        var rootSnapshot = FolderRepositoryAssertions.RequireSuccess(
            await scope.Folders.ReadAsync(mountId, root.PublicId!.Value));
        var childSnapshot = FolderRepositoryAssertions.RequireSuccess(
            await scope.Folders.ReadAsync(mountId, child.PublicId!.Value));

        // 독립 연결에서 C의 표시 이름·비교 이름·수정 시각·버전 8을 커밋한 뒤 같은 scope에서 다시 읽는다.
        var renamedAt = FolderRepositoryTestDatabase.UpdatedAt.AddMinutes(1);
        await sql.ExecuteAsync("""
            UPDATE directory_entries
            SET name = @Name, normalized_name = @NormalizedName, updated_at = @UpdatedAt, version = 8
            WHERE id = @Id
            """, new { Id = child.Id, Name = "Renamed Name", NormalizedName = "RENAMED NAME", UpdatedAt = renamedAt });
        var renamedRow = await FolderRepositoryAssertions.ReadEntryAsync(sql, child.Id);

        var rereadSnapshot = FolderRepositoryAssertions.RequireSuccess(
            await scope.Folders.ReadAsync(mountId, child.PublicId!.Value));

        Assert.Multiple(() =>
        {
            Assert.That(rootSnapshot!.Folder.Id, Is.EqualTo(root.Id));
            Assert.That(rootSnapshot.ParentFolderPublicId, Is.Null);
            Assert.That(childSnapshot!.Folder.Id, Is.EqualTo(child.Id));
            Assert.That(childSnapshot.Folder.ParentFolderId, Is.EqualTo(root.Id));
            Assert.That(childSnapshot.ParentFolderPublicId, Is.EqualTo(root.PublicId));
            Assert.That(childSnapshot.Folder.Version, Is.EqualTo(7));
            Assert.That(childSnapshot.Folder.Name, Is.EqualTo("Original Name"));
            Assert.That(childSnapshot.Folder.NormalizedName, Is.EqualTo("ORIGINAL NAME"));
            Assert.That(childSnapshot.Folder, Is.Not.SameAs(rereadSnapshot!.Folder));
            Assert.That(rereadSnapshot.Folder.Version, Is.EqualTo(8));
            Assert.That(rereadSnapshot.Folder.Name, Is.EqualTo("Renamed Name"));
            Assert.That(rereadSnapshot.Folder.NormalizedName, Is.EqualTo("RENAMED NAME"));
            Assert.That(rereadSnapshot.Folder.UpdatedAt, Is.EqualTo(renamedAt));
            Assert.That(scope.Context.ChangeTracker.Entries(), Is.Empty);
        });
        FolderRepositoryAssertions.AssertMatchesRow(rootSnapshot!.Folder, rootRow);
        FolderRepositoryAssertions.AssertMatchesRow(childSnapshot!.Folder, childRow);
        FolderRepositoryAssertions.AssertMatchesRow(rereadSnapshot!.Folder, renamedRow);
    }

    [Test]
    public async Task ReadAsync_RP_30_DB_02_WithMissingForeignOrFilePublicId_ShouldReturnSuccessNull()
    {
        var mountId = database!.MountId;
        var file = await database.InsertFileAsync(mountId, null, "File at root");
        var foreignFolder = await database.InsertFolderAsync(database.OtherMountId, null, "Folder in other mount");
        await using var scope = database.CreateScope();

        var results = new[]
        {
            await scope.Folders.ReadAsync(mountId, Guid.CreateVersion7()),
            await scope.Folders.ReadAsync(mountId, foreignFolder.PublicId!.Value),
            await scope.Folders.ReadAsync(mountId, file.PublicId!.Value),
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
    public async Task ReadAsync_RP_30_DB_03_WithPurgingOrPurgedFolder_ShouldReturnStoredLifecycle()
    {
        var mountId = database!.MountId;
        var purging = await database.InsertFolderAsync(
            mountId, null, "Purging folder", status: ContentLifecycleStatus.Purging);
        var purged = await database.InsertFolderAsync(
            mountId, null, "Purged folder", status: ContentLifecycleStatus.Purged);
        await using var sql = await database.OpenConnectionAsync();
        await using var scope = database.CreateScope();

        foreach (var seeded in new[] { purging, purged })
        {
            var snapshot = FolderRepositoryAssertions.RequireSuccess(
                await scope.Folders.ReadAsync(mountId, seeded.PublicId!.Value));
            var row = await FolderRepositoryAssertions.ReadEntryAsync(sql, seeded.Id);

            Assert.That(snapshot, Is.Not.Null);
            Assert.Multiple(() =>
            {
                Assert.That(snapshot!.Folder.Id, Is.EqualTo(seeded.Id));
                Assert.That(FolderRepositoryTestDatabase.ToLabel(snapshot.Folder.Status), Is.EqualTo(row.LifecycleStatus));
                Assert.That(snapshot.Folder.TrashedAt, Is.EqualTo(row.TrashedAt));
                Assert.That(snapshot.Folder.PurgedAt, Is.EqualTo(row.PurgedAt));
            });
        }
    }
}
