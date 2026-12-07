using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Folders;
using Dapper;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Folders;

/// <summary>RP-35 IFolderWriter.AddAsync·UpdateAsync의 PostgreSQL 계약이다.</summary>
[TestFixture]
[Category("Integration")]
[Category("FolderRepositoryContract")]
[NonParallelizable]
[Explicit]
public sealed class FolderWriterIntegrationTests
{
    private FolderRepositoryTestDatabase? database;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        database = new FolderRepositoryTestDatabase("cloudsharp_folder_writer_tests");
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
    public async Task AddAsync_RP_35_DB_01_WithoutActiveTransaction_ShouldPropagateInvalidOperationException()
    {
        await using var scope = database!.CreateScope();
        var folder = CreateFolder(database.MountId, null, "New folder");
        Assert.That(scope.Context.Database.CurrentTransaction, Is.Null);

        Assert.ThrowsAsync<InvalidOperationException>(() => scope.Writer.AddAsync(folder));
    }

    [Test]
    public async Task AddAsync_RP_35_DB_02_InsideTransaction_ShouldStageFolderAndEntrySharingOneGeneratedId()
    {
        var mountId = database!.MountId;
        var parent = await database.InsertFolderAsync(mountId, null, "Parent");
        var createdAt = FolderRepositoryTestDatabase.CreatedAt.AddMinutes(10);
        var folder = CreateFolder(mountId, parent.Id, "New folder", createdAt);
        await using var scope = database.CreateScope();
        await using var holder = await FolderRepositoryLocking.HoldAsync(scope, mountId, ContentTreeLockMode.Shared);

        var staged = await scope.Writer.AddAsync(folder);

        FolderRepositoryAssertions.AssertSuccess(staged);
        var stagedRows = await scope.CountEntriesAsync(folder.PublicId);
        Assert.Multiple(() =>
        {
            Assert.That(folder.Id, Is.Zero, "Registration must not write the generated id into the input.");
            Assert.That(stagedRows, Is.EqualTo(0), "Nothing is stored before the save.");
        });

        var saved = await scope.UnitOfWork.SaveChangesAsync();

        FolderRepositoryAssertions.AssertSuccess(saved);
        var joined = await scope.QuerySqlAsync<(long EntryId, long EntryMountId, long FolderId, long FolderMountId)>("""
            SELECT entry.id, entry.mount_id, folder.id, folder.mount_id
            FROM directory_entries AS entry
            JOIN folders AS folder ON folder.id = entry.id
            WHERE entry.public_id = @PublicId
            """, new { folder.PublicId });
        Assert.That(joined, Has.Count.EqualTo(1));
        Assert.Multiple(() =>
        {
            Assert.That(joined[0].EntryId, Is.Positive);
            Assert.That(joined[0].FolderId, Is.EqualTo(joined[0].EntryId));
            Assert.That(joined[0].EntryMountId, Is.EqualTo(mountId));
            Assert.That(joined[0].FolderMountId, Is.EqualTo(joined[0].EntryMountId));
            Assert.That(folder.Id, Is.Zero);
        });

        await holder.CommitAsync();

        await using var independent = await database.OpenConnectionAsync();
        var stored = ToStoredFolderRow(await independent.QuerySingleAsync("""
            SELECT entry.id, entry.space_id, entry.parent_folder_id, entry.public_id, entry.name, entry.normalized_name,
                   entry.created_by_user_id, entry.entry_type::text AS entry_type, entry.lifecycle_status::text AS lifecycle_status,
                   entry.version, entry.created_at, entry.updated_at, folder.mount_id
            FROM directory_entries AS entry
            JOIN folders AS folder ON folder.id = entry.id
            WHERE entry.public_id = @PublicId
            """, new { folder.PublicId }));
        Assert.Multiple(() =>
        {
            Assert.That(stored.Id, Is.EqualTo(joined[0].EntryId));
            Assert.That(stored.SpaceId, Is.EqualTo(FolderRepositoryTestDatabase.SpaceId));
            Assert.That(stored.ParentFolderId, Is.EqualTo(parent.Id));
            Assert.That(stored.PublicId, Is.EqualTo(folder.PublicId));
            Assert.That(stored.Name, Is.EqualTo("New folder"));
            Assert.That(stored.NormalizedName, Is.EqualTo("NEW FOLDER"));
            Assert.That(stored.CreatedByUserId, Is.EqualTo(FolderRepositoryTestDatabase.UserId));
            Assert.That(stored.EntryType, Is.EqualTo("FOLDER"));
            Assert.That(stored.LifecycleStatus, Is.EqualTo("ACTIVE"));
            Assert.That(stored.Version, Is.EqualTo(1));
            Assert.That(stored.CreatedAt, Is.EqualTo(createdAt));
            Assert.That(stored.UpdatedAt, Is.EqualTo(createdAt));
            Assert.That(stored.MountId, Is.EqualTo(mountId));
        });
    }

    [Test]
    public async Task AddAsync_RP_35_DB_04_WhenConcurrentInsertTakesNameFirst_ShouldReturnContentNameConflictForLateSave()
    {
        var mountId = database!.MountId;
        var winner = CreateFolder(mountId, null, "Report");
        var loser = CreateFolder(mountId, null, "Report");
        await using var winnerScope = database.CreateScope();
        await using var winnerLock = await FolderRepositoryLocking.HoldAsync(winnerScope, mountId, ContentTreeLockMode.Shared);
        await using var loserScope = database.CreateScope();
        await using var loserLock = await FolderRepositoryLocking.HoldAsync(loserScope, mountId, ContentTreeLockMode.Shared);

        foreach (var (scope, folder) in new[] { (winnerScope, winner), (loserScope, loser) })
        {
            var occupied = FolderRepositoryAssertions.RequireSuccess(
                await scope.NameConflicts.ExistsAsync(mountId, null, "REPORT", null));
            Assert.That(occupied, Is.False);
            FolderRepositoryAssertions.AssertSuccess(await scope.Writer.AddAsync(folder));
        }

        FolderRepositoryAssertions.AssertSuccess(await winnerScope.UnitOfWork.SaveChangesAsync());
        await winnerLock.CommitAsync();

        var lateSave = await loserScope.UnitOfWork.SaveChangesAsync();

        FolderRepositoryAssertions.AssertErrorCode(lateSave, ErrorCodes.Content.NameConflict);
        await loserLock.RollbackAsync();

        await using var independent = await database.OpenConnectionAsync();
        var reports = await independent.QueryAsync<Guid>("""
            SELECT entry.public_id
            FROM directory_entries AS entry
            JOIN folders AS folder ON folder.id = entry.id
            WHERE entry.mount_id = @MountId AND entry.parent_folder_id IS NULL AND entry.normalized_name = 'REPORT'
            """, new { MountId = mountId });
        var loserRows = await independent.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM directory_entries WHERE public_id = @PublicId", new { loser.PublicId });
        Assert.Multiple(() =>
        {
            Assert.That(reports, Is.EqualTo(new[] { winner.PublicId }));
            Assert.That(loserRows, Is.Zero);
        });
    }

    [Test]
    public async Task UpdateAsync_RP_35_DB_05_WithoutActiveTransaction_ShouldPropagateInvalidOperationException()
    {
        var seeded = await database!.InsertFolderAsync(database.MountId, null, "Existing", version: 5);
        await using var scope = database.CreateScope();
        var snapshot = await LoadSnapshotAsync(scope, seeded.Id);
        Assert.That(scope.Context.Database.CurrentTransaction, Is.Null);

        Assert.ThrowsAsync<InvalidOperationException>(
            () => scope.Writer.UpdateAsync(snapshot, expectedVersion: snapshot.Version));
    }

    [Test]
    public async Task UpdateAsync_RP_35_DB_06_TwiceInOneTransaction_ShouldSaveOnlyDirectoryEntryChanges()
    {
        var mountId = database!.MountId;
        var seeded = await database.InsertFolderAsync(mountId, null, "First name", "FIRST NAME", version: 5);
        var parent = await database.InsertFolderAsync(mountId, null, "New parent");
        var changedAt = FolderRepositoryTestDatabase.UpdatedAt.AddMinutes(1);
        var renamedAt = changedAt.AddMinutes(1);
        await using var scope = database.CreateScope();
        Assert.That(scope.Context.Folders.Local, Is.Empty, "A's scope must not track F before the first read.");
        await using var holder = await FolderRepositoryLocking.HoldAsync(scope, mountId, ContentTreeLockMode.Exclusive);
        using var recorder = new NpgsqlCommandRecorder();

        var snapshot = FolderRepositoryAssertions.RequireSuccess(
            await scope.Folders.ReadAsync(mountId, seeded.PublicId!.Value))!.Folder;
        Assert.That(snapshot.Version, Is.EqualTo(5));
        FolderRepositoryAssertions.AssertSuccess(snapshot.UpdateNameAndParent("Second name", parent.Id, changedAt));
        FolderRepositoryAssertions.AssertSuccess(await scope.Writer.UpdateAsync(snapshot, expectedVersion: 5));

        var beforeSave = await scope.FindEntryAsync(seeded.Id);
        Assert.Multiple(() =>
        {
            Assert.That(beforeSave!.Name, Is.EqualTo("First name"));
            Assert.That(beforeSave.ParentFolderId, Is.Null);
            Assert.That(beforeSave.Version, Is.EqualTo(5));
        });

        FolderRepositoryAssertions.AssertSuccess(await scope.UnitOfWork.SaveChangesAsync());

        var reread = FolderRepositoryAssertions.RequireSuccess(
            await scope.Folders.ReadAsync(mountId, seeded.PublicId!.Value))!.Folder;
        Assert.That(reread.Version, Is.EqualTo(6));
        FolderRepositoryAssertions.AssertSuccess(reread.Rename("Third name", renamedAt));
        FolderRepositoryAssertions.AssertSuccess(await scope.Writer.UpdateAsync(reread, expectedVersion: 6));

        FolderRepositoryAssertions.AssertSuccess(await scope.UnitOfWork.SaveChangesAsync());

        Assert.Multiple(() =>
        {
            Assert.That(recorder.UpdateTargets, Is.Not.Empty);
            Assert.That(recorder.UpdateTargets, Is.All.EqualTo("DIRECTORY_ENTRIES"));
        });

        await holder.CommitAsync();

        await using var independent = await database.OpenConnectionAsync();
        var entry = await FolderRepositoryAssertions.ReadEntryAsync(independent, seeded.Id);
        var folderRow = await independent.QuerySingleAsync<(long Id, long MountId)>(
            "SELECT id, mount_id FROM folders WHERE id = @Id", new { Id = seeded.Id });
        Assert.Multiple(() =>
        {
            Assert.That(entry.Id, Is.EqualTo(folderRow.Id));
            Assert.That(folderRow.MountId, Is.EqualTo(mountId));
            Assert.That(entry.MountId, Is.EqualTo(folderRow.MountId));
            Assert.That(entry.Name, Is.EqualTo("Third name"));
            Assert.That(entry.NormalizedName, Is.EqualTo("THIRD NAME"));
            Assert.That(entry.ParentFolderId, Is.EqualTo(parent.Id));
            Assert.That(entry.Version, Is.EqualTo(7));
        });
    }

    [Test]
    public async Task UpdateAsync_RP_35_DB_07_WithStaleExpectedVersion_ShouldReturnPreconditionFailed()
    {
        var seeded = await database!.InsertFolderAsync(database.MountId, null, "Original", version: 5);
        await using var scope = database.CreateScope();
        var snapshot = await LoadSnapshotAsync(scope, seeded.Id);
        var committedAt = await CommitCompetingRenameAsync(seeded.Id);

        // A는 자신이 읽은 스냅샷에 두 번의 이름 변경을 적용해 도메인 버전을 7로 만든다.
        FolderRepositoryAssertions.AssertSuccess(snapshot.Rename("A first name", committedAt.AddMinutes(1)));
        FolderRepositoryAssertions.AssertSuccess(snapshot.Rename("A second name", committedAt.AddMinutes(2)));
        Assert.That(snapshot.Version, Is.EqualTo(7));

        await using var holder = await FolderRepositoryLocking.HoldAsync(scope, database.MountId, ContentTreeLockMode.Shared);
        FolderRepositoryAssertions.AssertSuccess(await scope.Writer.UpdateAsync(snapshot, expectedVersion: 5));

        var saved = await scope.UnitOfWork.SaveChangesAsync();

        FolderRepositoryAssertions.AssertErrorCode(saved, ErrorCodes.Common.PreconditionFailed);
        await holder.RollbackAsync();

        await using var independent = await database.OpenConnectionAsync();
        var entry = await FolderRepositoryAssertions.ReadEntryAsync(independent, seeded.Id);
        Assert.Multiple(() =>
        {
            Assert.That(entry.Name, Is.EqualTo(CompetingName));
            Assert.That(entry.Version, Is.EqualTo(6));
        });
    }

    [Test]
    public async Task UpdateAsync_RP_35_DB_08_WithTrackedRowAndNoValueChanges_ShouldStillReturnPreconditionFailed()
    {
        var seeded = await database!.InsertFolderAsync(database.MountId, null, "Original", version: 5);
        await using var scope = database.CreateScope();
        var snapshot = await LoadSnapshotAsync(scope, seeded.Id, track: true);
        Assert.Multiple(() =>
        {
            Assert.That(scope.Context.Folders.Local.Single().Id, Is.EqualTo(seeded.Id));
            Assert.That(scope.Context.Entry(scope.Context.Folders.Local.Single().Entry).Property(entry => entry.Version).CurrentValue, Is.EqualTo(5));
            Assert.That(snapshot.Version, Is.EqualTo(5));
        });
        await CommitCompetingRenameAsync(seeded.Id);

        await using var holder = await FolderRepositoryLocking.HoldAsync(scope, database.MountId, ContentTreeLockMode.Shared);
        FolderRepositoryAssertions.AssertSuccess(await scope.Writer.UpdateAsync(snapshot, expectedVersion: 5));

        var saved = await scope.UnitOfWork.SaveChangesAsync();

        FolderRepositoryAssertions.AssertErrorCode(saved, ErrorCodes.Common.PreconditionFailed);
        await holder.RollbackAsync();

        await using var independent = await database.OpenConnectionAsync();
        var entry = await FolderRepositoryAssertions.ReadEntryAsync(independent, seeded.Id);
        Assert.Multiple(() =>
        {
            Assert.That(entry.Name, Is.EqualTo(CompetingName));
            Assert.That(entry.Version, Is.EqualTo(6));
        });
    }

    [Test]
    public async Task UpdateAsync_RP_35_DB_10_WhenConcurrentRenameTakesNameFirst_ShouldReturnContentNameConflictForLateSave()
    {
        var mountId = database!.MountId;
        var parent = await database.InsertFolderAsync(mountId, null, "Parent");
        var winner = await database.InsertFolderAsync(mountId, parent.Id, "First", "FIRST");
        var loser = await database.InsertFolderAsync(mountId, parent.Id, "Second", "SECOND");
        var renamedAt = FolderRepositoryTestDatabase.UpdatedAt.AddMinutes(1);
        await using var winnerScope = database.CreateScope();
        await using var winnerLock = await FolderRepositoryLocking.HoldAsync(winnerScope, mountId, ContentTreeLockMode.Shared);
        await using var loserScope = database.CreateScope();
        await using var loserLock = await FolderRepositoryLocking.HoldAsync(loserScope, mountId, ContentTreeLockMode.Shared);

        var winnerSnapshot = FolderRepositoryAssertions.RequireSuccess(
            await winnerScope.Folders.ReadAsync(mountId, winner.PublicId!.Value))!.Folder;
        var loserSnapshot = FolderRepositoryAssertions.RequireSuccess(
            await loserScope.Folders.ReadAsync(mountId, loser.PublicId!.Value))!.Folder;
        var winnerExpectedVersion = winnerSnapshot.Version;
        var loserExpectedVersion = loserSnapshot.Version;
        foreach (var scope in new[] { winnerScope, loserScope })
        {
            var occupied = FolderRepositoryAssertions.RequireSuccess(
                await scope.NameConflicts.ExistsAsync(mountId, parent.Id, "REPORT", null));
            Assert.That(occupied, Is.False);
        }

        FolderRepositoryAssertions.AssertSuccess(winnerSnapshot.Rename("Report", renamedAt));
        FolderRepositoryAssertions.AssertSuccess(loserSnapshot.Rename("Report", renamedAt));
        FolderRepositoryAssertions.AssertSuccess(await winnerScope.Writer.UpdateAsync(winnerSnapshot, winnerExpectedVersion));
        FolderRepositoryAssertions.AssertSuccess(await loserScope.Writer.UpdateAsync(loserSnapshot, loserExpectedVersion));

        FolderRepositoryAssertions.AssertSuccess(await winnerScope.UnitOfWork.SaveChangesAsync());
        await winnerLock.CommitAsync();

        var lateSave = await loserScope.UnitOfWork.SaveChangesAsync();

        FolderRepositoryAssertions.AssertErrorCode(lateSave, ErrorCodes.Content.NameConflict);
        await loserLock.RollbackAsync();

        await using var independent = await database.OpenConnectionAsync();
        var reports = await independent.QueryAsync<long>(
            "SELECT id FROM directory_entries WHERE mount_id = @MountId AND parent_folder_id = @ParentFolderId AND normalized_name = 'REPORT'",
            new { MountId = mountId, ParentFolderId = parent.Id });
        var loserEntry = await FolderRepositoryAssertions.ReadEntryAsync(independent, loser.Id);
        Assert.Multiple(() =>
        {
            Assert.That(reports, Is.EqualTo(new[] { winner.Id }));
            Assert.That(loserEntry.Name, Is.EqualTo("Second"));
            Assert.That(loserEntry.NormalizedName, Is.EqualTo("SECOND"));
            Assert.That(loserEntry.Version, Is.EqualTo(1));
        });
    }

    private const string CompetingName = "Competing name";

    private sealed record StoredFolderRow(
        long Id,
        long SpaceId,
        long? ParentFolderId,
        Guid PublicId,
        string Name,
        string NormalizedName,
        long CreatedByUserId,
        string EntryType,
        string LifecycleStatus,
        long Version,
        DateTimeOffset CreatedAt,
        DateTimeOffset UpdatedAt,
        long MountId);

    private static StoredFolderRow ToStoredFolderRow(dynamic row) => new(
        (long)row.id,
        (long)row.space_id,
        (long?)row.parent_folder_id,
        (Guid)row.public_id,
        (string)row.name,
        (string)row.normalized_name,
        (long)row.created_by_user_id,
        (string)row.entry_type,
        (string)row.lifecycle_status,
        (long)row.version,
        (DateTimeOffset)row.created_at,
        (DateTimeOffset)row.updated_at,
        (long)row.mount_id);

    private static Folder CreateFolder(long mountId, long? parentFolderId, string name, DateTimeOffset? createdAt = null)
    {
        var created = Folder.Create(
            FolderRepositoryTestDatabase.SpaceId,
            mountId,
            parentFolderId,
            FolderRepositoryTestDatabase.UserId,
            name,
            createdAt ?? FolderRepositoryTestDatabase.CreatedAt);
        FolderRepositoryAssertions.AssertSuccess(created);
        return created.Value;
    }

    /// <summary>저장된 폴더를 영속성 엔티티에서 스냅샷으로 복원한다. <paramref name="track"/>이면 scope가 행을 추적한 채로 둔다.</summary>
    private static async Task<Folder> LoadSnapshotAsync(FolderRepositoryScope scope, long id, bool track = false)
    {
        var folders = scope.Context.Folders.Include(folder => folder.Entry);
        var entity = await (track ? folders : folders.AsNoTracking()).SingleAsync(folder => folder.Id == id);
        return entity.ToDomain();
    }

    /// <summary>B가 이름을 바꿔 버전 6으로 커밋하고 그 수정 시각을 반환한다.</summary>
    private async Task<DateTimeOffset> CommitCompetingRenameAsync(long id)
    {
        var committedAt = FolderRepositoryTestDatabase.UpdatedAt.AddMinutes(1);
        await using var competitor = await database!.OpenConnectionAsync();
        await competitor.ExecuteAsync("""
            UPDATE directory_entries
            SET name = @Name, normalized_name = @NormalizedName, version = 6, updated_at = @UpdatedAt
            WHERE id = @Id
            """, new { Id = id, Name = CompetingName, NormalizedName = CompetingName.ToUpperInvariant(), UpdatedAt = committedAt });
        return committedAt;
    }
}
