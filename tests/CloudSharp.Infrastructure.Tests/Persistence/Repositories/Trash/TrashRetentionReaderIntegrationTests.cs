using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.Domain.TrashOperations;
using Dapper;
using NUnit.Framework;
using static CloudSharp.Infrastructure.Tests.Persistence.Repositories.FolderRepositoryAssertions;
using static CloudSharp.Infrastructure.Tests.Persistence.Repositories.FolderRepositoryTestDatabase;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Trash;

/// <summary>RP-77 ITrashRetentionReader의 PostgreSQL 계약이다.</summary>
[TestFixture]
[Category("Integration")]
[NonParallelizable]
public sealed class TrashRetentionReaderIntegrationTests
{
    private const int BatchLimit = 2;

    private readonly FolderRepositoryTestDatabase database = new("cloudsharp_trash_retention_reader", BatchLimit);
    private TrashRepositoryTestData data = null!;

    [OneTimeSetUp]
    public async Task StartAsync()
    {
        await database.StartAsync();
        data = new TrashRepositoryTestData(database);
    }

    [SetUp]
    public Task ResetAsync() => database.ResetAsync();

    [OneTimeTearDown]
    public async Task StopAsync() => await database.DisposeAsync();

    [Test]
    [Property("CaseId", "RP-77-DB-01")]
    public async Task ReadExpiredAsync_ShouldReturnOnlyExpiredTrashRootsInclusively()
    {
        await using var database = new FolderRepositoryTestDatabase("cloudsharp_trash_retention_reader_batch_three", 3);
        await database.StartAsync();
        await database.ResetAsync();
        var data = new TrashRepositoryTestData(database);
        var t = FolderRepositoryTestDatabase.CreatedAt;
        var rootA = await database.InsertFolderAsync(database.MountId, null, "A", createdAt: t.AddHours(-6));
        var childOfA = await database.InsertFileAsync(database.MountId, rootA.Id, "a.txt", createdAt: t.AddHours(-6));
        var operationA = await data.InsertOperationAsync(
            TrashOperationType.Trash, rootA, TrashOperationStatus.Completed);
        await data.SetStatesAsync(
            ContentLifecycleStatus.Trashed, operationA, [rootA, childOfA], trashedAt: t.AddTicks(-10));
        var rootBEntry = await database.InsertFileAsync(
            database.MountId, null, "B", createdAt: t.AddHours(-6), updatedAt: FolderRepositoryTestDatabase.UpdatedAt);
        var rootBOperation = await data.InsertOperationAsync(
            TrashOperationType.Trash, rootBEntry, TrashOperationStatus.Completed);
        await data.SetStatesAsync(ContentLifecycleStatus.Trashed, rootBOperation, [rootBEntry], trashedAt: t);
        var rootB = (Entry: rootBEntry, Operation: rootBOperation);
        var rootCEntry = await database.InsertFileAsync(
            database.MountId, null, "C", createdAt: t.AddHours(-6), updatedAt: FolderRepositoryTestDatabase.UpdatedAt);
        var rootCOperation = await data.InsertOperationAsync(
            TrashOperationType.Trash, rootCEntry, TrashOperationStatus.Completed);
        await data.SetStatesAsync(
            ContentLifecycleStatus.Trashed, rootCOperation, [rootCEntry], trashedAt: t.AddTicks(10));
        var rootC = (Entry: rootCEntry, Operation: rootCOperation);
        var expiredChild = await database.InsertFolderAsync(database.MountId, rootA.Id, "D", createdAt: t.AddHours(-6));
        var expiredChildOperation = await data.InsertOperationAsync(
            TrashOperationType.Trash, expiredChild, TrashOperationStatus.Completed);
        await data.SetStatesAsync(
            ContentLifecycleStatus.Trashed, expiredChildOperation, [expiredChild], trashedAt: t.AddTicks(-10));
        var restoring = await database.InsertFolderAsync(database.MountId, null, "restoring", createdAt: t.AddHours(-6));
        var restoringOperation = await data.InsertOperationAsync(
            TrashOperationType.Trash, restoring, TrashOperationStatus.Completed);
        await data.SetStatesAsync(
            ContentLifecycleStatus.Restoring, restoringOperation, [restoring], trashedAt: t.AddTicks(-10));
        var purging = await database.InsertFolderAsync(database.MountId, null, "purging", createdAt: t.AddHours(-6));
        var purgingOperation = await data.InsertOperationAsync(
            TrashOperationType.Trash, purging, TrashOperationStatus.Completed);
        await data.SetStatesAsync(
            ContentLifecycleStatus.Purging, purgingOperation, [purging], trashedAt: t.AddTicks(-10));
        await using var scope = database.CreateScope();

        var expired = RequireSuccess(await scope.TrashRetention.ReadExpiredAsync(t));

        Assert.Multiple(() =>
        {
            Assert.That(expired, Has.Count.EqualTo(3));
            Assert.That(expired.Select(candidate => candidate.Target.PublicId).Distinct().Count(), Is.EqualTo(3));
            Assert.That(expired.Select(candidate => candidate.Target.PublicId), Is.EquivalentTo(new[]
            {
                rootA.PublicId!.Value,
                rootB.Entry.PublicId!.Value,
                expiredChild.PublicId!.Value,
            }));
            Assert.That(expired.Select(candidate => candidate.Target.PublicId), Has.No.Member(rootC.Entry.PublicId!.Value));
            Assert.That(expired.Select(candidate => candidate.Target.PublicId), Has.No.Member(childOfA.PublicId!.Value));
            Assert.That(expired.Select(candidate => candidate.Target.PublicId), Has.No.Member(restoring.PublicId!.Value));
            Assert.That(expired.Select(candidate => candidate.Target.PublicId), Has.No.Member(purging.PublicId!.Value));
        });
        foreach (var candidate in expired)
        {
            Assert.Multiple(() =>
            {
                Assert.That(candidate.SpaceId, Is.EqualTo(SpaceId));
                Assert.That(candidate.MountId, Is.EqualTo(database.MountId));
            });
        }
        Assert.Multiple(() =>
        {
            Assert.That(expired.Single(candidate => candidate.Target.PublicId == rootA.PublicId!.Value).Target.Type,
                Is.EqualTo(CloudSharp.Core.UseCases.Contents.Dtos.ContentEntryType.Folder));
            Assert.That(expired.Single(candidate => candidate.Target.PublicId == rootB.Entry.PublicId!.Value).Target.Type,
                Is.EqualTo(CloudSharp.Core.UseCases.Contents.Dtos.ContentEntryType.File));
            Assert.That(expired.Single(candidate => candidate.Target.PublicId == expiredChild.PublicId!.Value).Target.Type,
                Is.EqualTo(CloudSharp.Core.UseCases.Contents.Dtos.ContentEntryType.Folder));
        });
    }

    [Test]
    [Property("CaseId", "RP-77-DB-02")]
    public async Task ReadExpiredAsync_ShouldIncludeArchivedAndExcludeDeletingSpacesBeforeLimit()
    {
        var t = FolderRepositoryTestDatabase.CreatedAt;
        await data.SetMountStatusAsync(database.MountId, MountStatus.Archived, t);
        var activeSpaceArchivedMountRoot = await SeedRootAsync(
            false, "active-space.txt", trashedAt: t.AddHours(-1));

        var archivedSpace = await data.InsertSpaceAsync(SpaceStatus.Archived, t);
        var archivedSpaceMount = await data.InsertMountAsync(archivedSpace.Id, "Archived space mount", at: t);
        var archivedSpaceRoot = await SeedRootAsync(
            false, "archived-space.txt", trashedAt: t.AddHours(-2), mountId: archivedSpaceMount.Id);

        var deletingSpace = await data.InsertSpaceAsync(SpaceStatus.Deleting, t);
        var deletingSpaceMount = await data.InsertMountAsync(deletingSpace.Id, "Deleting space mount", at: t);
        var deletingSpaceRoot = await SeedRootAsync(
            false, "deleting-space.txt", trashedAt: t.AddHours(-3), mountId: deletingSpaceMount.Id);

        var deletedSpace = await data.InsertSpaceAsync(SpaceStatus.Deleted, t);
        var deletedSpaceMount = await data.InsertMountAsync(deletedSpace.Id, "Deleted space mount", at: t);
        var deletedSpaceRoot = await SeedRootAsync(
            false, "deleted-space.txt", trashedAt: t.AddHours(-4), mountId: deletedSpaceMount.Id);
        await using var scope = database.CreateScope();

        var expired = RequireSuccess(await scope.TrashRetention.ReadExpiredAsync(t));

        Assert.Multiple(() =>
        {
            Assert.That(expired, Has.Count.EqualTo(BatchLimit));
            Assert.That(expired.Select(candidate => candidate.Target.PublicId), Is.EquivalentTo(new[]
            {
                activeSpaceArchivedMountRoot.Entry.PublicId!.Value,
                archivedSpaceRoot.Entry.PublicId!.Value,
            }));
            Assert.That(expired.Select(candidate => candidate.Target.PublicId), Has.No.Member(deletingSpaceRoot.Entry.PublicId!.Value));
            Assert.That(expired.Select(candidate => candidate.Target.PublicId), Has.No.Member(deletedSpaceRoot.Entry.PublicId!.Value));
        });
        var archivedCandidate = expired.Single(candidate => candidate.Target.PublicId == archivedSpaceRoot.Entry.PublicId!.Value);
        Assert.Multiple(() =>
        {
            Assert.That(archivedCandidate.SpaceId, Is.EqualTo(archivedSpace.Id));
            Assert.That(archivedCandidate.MountId, Is.EqualTo(archivedSpaceMount.Id));
        });
    }

    [Test]
    [Property("CaseId", "RP-77-DB-03")]
    public async Task ReadExpiredAsync_ShouldLimitDeterministicallyAndReflectRestoredRoot()
    {
        var t = FolderRepositoryTestDatabase.CreatedAt;
        var rootA = await SeedRootAsync(false, "A", trashedAt: t.AddHours(-2));
        var rootB = await SeedRootAsync(false, "B", trashedAt: t.AddHours(-1));
        var rootC = await SeedRootAsync(false, "C", trashedAt: t.AddHours(-1));
        var operationsBefore = await data.ReadOperationRowsAsync();
        await using var sql = await database.OpenConnectionAsync();
        var eventsBefore = await sql.ExecuteScalarAsync<int>("SELECT COUNT(*)::int FROM outbox_events");
        await using (var scope = database.CreateScope())
        {
            var first = RequireSuccess(await scope.TrashRetention.ReadExpiredAsync(t));
            var second = RequireSuccess(await scope.TrashRetention.ReadExpiredAsync(t));
            Assert.Multiple(() =>
            {
                Assert.That(first, Has.Count.EqualTo(BatchLimit));
                Assert.That(second, Has.Count.EqualTo(BatchLimit));
                Assert.That(first.Select(candidate => candidate.Target.PublicId), Is.EqualTo(new[]
                {
                    rootA.Entry.PublicId!.Value,
                    rootB.Entry.PublicId!.Value,
                }));
                Assert.That(second.Select(candidate => candidate.Target.PublicId), Is.EqualTo(new[]
                {
                    rootA.Entry.PublicId!.Value,
                    rootB.Entry.PublicId!.Value,
                }));
            });
        }

        var operationsAfterRead = await data.ReadOperationRowsAsync();
        var eventsAfterRead = await sql.ExecuteScalarAsync<int>("SELECT COUNT(*)::int FROM outbox_events");
        Assert.Multiple(() =>
        {
            Assert.That(operationsAfterRead, Is.EqualTo(operationsBefore));
            Assert.That(eventsAfterRead, Is.EqualTo(eventsBefore));
        });

        await sql.ExecuteAsync("""
            UPDATE directory_entries
            SET lifecycle_status = 'ACTIVE'::content_lifecycle_status_t, trash_operation_id = NULL,
                trashed_at = NULL, purged_at = NULL, version = version + 1, updated_at = @UpdatedAt
            WHERE id = @Id
            """, new { rootA.Entry.Id, UpdatedAt = FolderRepositoryTestDatabase.UpdatedAt.AddMinutes(5) });
        await using var readScope = database.CreateScope();
        var afterRestore = RequireSuccess(await readScope.TrashRetention.ReadExpiredAsync(t));
        Assert.Multiple(() =>
        {
            Assert.That(afterRestore, Has.Count.EqualTo(BatchLimit));
            Assert.That(afterRestore.Select(candidate => candidate.Target.PublicId), Is.EqualTo(new[]
            {
                rootB.Entry.PublicId!.Value,
                rootC.Entry.PublicId!.Value,
            }));
        });
    }

    [Test]
    [Property("CaseId", "RP-77-DB-04")]
    public async Task ReadExpiredAsync_ShouldReturnEmptyWithoutClaimingOperationsWhenNothingExpired()
    {
        var t = FolderRepositoryTestDatabase.CreatedAt;
        await SeedRootAsync(false, "not-expired.txt", trashedAt: t.AddTicks(10));
        var purging = await database.InsertFolderAsync(database.MountId, null, "purging", createdAt: t.AddHours(-6));
        var purgingOperation = await data.InsertOperationAsync(
            TrashOperationType.Trash, purging, TrashOperationStatus.Completed);
        await data.SetStatesAsync(
            ContentLifecycleStatus.Purging, purgingOperation, [purging], trashedAt: t.AddTicks(-10));
        var operationsBefore = await data.ReadOperationRowsAsync();
        await using var sql = await database.OpenConnectionAsync();
        var eventsBefore = await sql.ExecuteScalarAsync<int>("SELECT COUNT(*)::int FROM outbox_events");
        await using var scope = database.CreateScope();

        var expired = RequireSuccess(await scope.TrashRetention.ReadExpiredAsync(t));

        var operationsAfter = await data.ReadOperationRowsAsync();
        var eventsAfter = await sql.ExecuteScalarAsync<int>("SELECT COUNT(*)::int FROM outbox_events");
        Assert.Multiple(() =>
        {
            Assert.That(expired, Is.Empty);
            Assert.That(operationsAfter, Is.EqualTo(operationsBefore));
            Assert.That(eventsAfter, Is.EqualTo(eventsBefore));
        });
    }

    private async Task<(SeededEntry Entry, SeededOperation Operation)> SeedRootAsync(
        bool folder,
        string name,
        DateTimeOffset trashedAt,
        long? mountId = null)
    {
        var mount = mountId ?? database.MountId;
        var created = FolderRepositoryTestDatabase.CreatedAt.AddHours(-6);
        SeededEntry entry = folder
            ? await database.InsertFolderAsync(mount, null, name, createdAt: created)
            : await database.InsertFileAsync(mount, null, name, createdAt: created, updatedAt: FolderRepositoryTestDatabase.UpdatedAt);
        var operation = await data.InsertOperationAsync(
            TrashOperationType.Trash, entry, TrashOperationStatus.Completed);
        await data.SetStatesAsync(ContentLifecycleStatus.Trashed, operation, [entry], trashedAt: trashedAt);
        return (entry, operation);
    }
}
