using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.Domain.TrashOperations;
using CloudSharp.Infrastructure.Tests.Persistence.Repositories.Files;
using Dapper;
using Npgsql;
using NUnit.Framework;
using static CloudSharp.Infrastructure.Tests.Persistence.Repositories.FolderRepositoryAssertions;
using static CloudSharp.Infrastructure.Tests.Persistence.Repositories.FolderRepositoryTestDatabase;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Trash;

/// <summary>RP-80~81 IPurgedContentCleaner의 PostgreSQL 계약이다.</summary>
[TestFixture]
[Category("Integration")]
[NonParallelizable]
public sealed class PurgedContentCleanerIntegrationTests
{
    private readonly FolderRepositoryTestDatabase database = new("cloudsharp_trash_purged_cleaner");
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
    [Property("CaseId", "RP-80-DB-01")]
    public async Task DeleteCompletedOperationsAsync_ShouldDeleteOnlyCompletedOperationsAtOrBeforeCutoff()
    {
        var t = FolderRepositoryTestDatabase.CreatedAt;
        var created = t.AddHours(-2);
        var operationA = await SeedCompletedOperationAsync(t.AddTicks(-10), created);
        var operationB = await SeedCompletedOperationAsync(t, created);
        var operationC = await SeedCompletedOperationAsync(t.AddTicks(10), created);
        var pendingTarget = await database.InsertFileAsync(database.MountId, null, "pending.txt");
        var processingTarget = await database.InsertFileAsync(database.MountId, null, "processing.txt");
        var failedTarget = await database.InsertFileAsync(database.MountId, null, "failed.txt");
        var pending = await data.InsertOperationAsync(
            TrashOperationType.Trash, pendingTarget, TrashOperationStatus.Pending,
            createdAt: created, updatedAt: t.AddHours(-1));
        var processing = await data.InsertOperationAsync(
            TrashOperationType.Trash, processingTarget, TrashOperationStatus.Processing,
            createdAt: created, updatedAt: t.AddHours(-1), startedAt: t.AddHours(-1),
            leaseExpiresAt: t.AddHours(-1).AddMinutes(5), attempt: 2, workerId: "worker-old", processedCount: 1);
        var failed = await data.InsertOperationAsync(
            TrashOperationType.Trash, failedTarget, TrashOperationStatus.Failed,
            createdAt: created, updatedAt: t.AddHours(-1), startedAt: t.AddHours(-1),
            completedAt: t.AddHours(-1), attempt: 3, lastErrorCode: CloudSharp.Core.Common.Errors.ErrorCodes.Trash.RetryExhausted);
        var keptBefore = new Dictionary<long, TrashOperationRow>
        {
            [operationC.Id] = await data.ReadOperationAsync(operationC.Id),
            [pending.Id] = await data.ReadOperationAsync(pending.Id),
            [processing.Id] = await data.ReadOperationAsync(processing.Id),
            [failed.Id] = await data.ReadOperationAsync(failed.Id),
        };
        await using (var scope = database.CreateScope())
        {
            await using var transaction = await scope.Context.Database.BeginTransactionAsync();
            AssertSuccess(await scope.PurgedContent.DeleteCompletedOperationsAsync(t));
            AssertSuccess(await scope.UnitOfWork.SaveChangesAsync());
            await transaction.CommitAsync();
        }

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(await data.FindOperationAsync(operationA.Id), Is.Null);
            Assert.That(await data.FindOperationAsync(operationB.Id), Is.Null);
        });
        foreach (var (id, before) in keptBefore)
        {
            Assert.That(await data.ReadOperationAsync(id), Is.EqualTo(before));
        }
    }

    [Test]
    [Property("CaseId", "RP-80-DB-02")]
    public async Task DeleteCompletedOperationsAsync_ShouldDetachPurgedItemsAndPreserveOtherReferences()
    {
        var t = FolderRepositoryTestDatabase.CreatedAt;
        var created = t.AddHours(-5);
        var itemA1 = await database.InsertFolderAsync(
            database.MountId, null, "A1", status: ContentLifecycleStatus.Purged,
            createdAt: created, trashedAt: t.AddHours(-3), purgedAt: t.AddHours(-1));
        var itemA2 = await database.InsertFileAsync(
            database.MountId, null, "A2.txt", status: ContentLifecycleStatus.Purged,
            createdAt: created, trashedAt: t.AddHours(-3), purgedAt: t.AddHours(-2));
        var operationA = await SeedCompletedOperationAsync(t, created, itemA1, TrashOperationType.Purge);
        await data.SetStatesAsync(ContentLifecycleStatus.Purged, operationA, [itemA1],
            trashedAt: t.AddHours(-3), purgedAt: t.AddHours(-1));
        await data.SetStatesAsync(ContentLifecycleStatus.Purged, operationA, [itemA2],
            trashedAt: t.AddHours(-3), purgedAt: t.AddHours(-2));

        var itemB1 = await database.InsertFolderAsync(
            database.MountId, null, "B1", status: ContentLifecycleStatus.Purged,
            createdAt: created, trashedAt: t.AddHours(-2), purgedAt: t.AddHours(-1));
        var itemB2 = await database.InsertFileAsync(
            database.MountId, null, "B2.txt", createdAt: created);
        var operationB = await SeedCompletedOperationAsync(t, created, itemB1, TrashOperationType.Purge);
        await data.SetStatesAsync(ContentLifecycleStatus.Purged, operationB, [itemB1],
            trashedAt: t.AddHours(-2), purgedAt: t.AddHours(-1));
        await data.SetStatesAsync(ContentLifecycleStatus.Trashed, operationB, [itemB2], trashedAt: t.AddHours(-2));

        var itemC = await database.InsertFolderAsync(
            database.MountId, null, "C", status: ContentLifecycleStatus.Restoring,
            createdAt: created, trashedAt: t.AddHours(-1));
        var operationC = await SeedCompletedOperationAsync(t, created, itemC, TrashOperationType.Trash);
        await data.SetStatesAsync(ContentLifecycleStatus.Restoring, operationC, [itemC], trashedAt: t.AddHours(-1));

        var referencedIds = new[] { itemA1.Id, itemA2.Id, itemB1.Id, itemB2.Id, itemC.Id };
        await using var sql = await database.OpenConnectionAsync();
        var entriesBefore = await ReadReferencesAsync(sql, referencedIds);
        var operationsBefore = (await data.ReadOperationRowsAsync()).Where(row => row.Id != operationA.Id)
            .OrderBy(row => row.Id).ToArray();

        await using (var scope = database.CreateScope())
        {
            await using var transaction = await scope.Context.Database.BeginTransactionAsync();
            AssertSuccess(await scope.PurgedContent.DeleteCompletedOperationsAsync(t));
            AssertSuccess(await scope.UnitOfWork.SaveChangesAsync());
            await transaction.CommitAsync();
        }

        var entriesAfter = await ReadReferencesAsync(sql, referencedIds);
        var operationsAfter = (await data.ReadOperationRowsAsync()).OrderBy(row => row.Id).ToArray();
        await Assert.MultipleAsync(async () =>
        {
            Assert.That(await data.FindOperationAsync(operationA.Id), Is.Null);
            Assert.That(operationsAfter, Is.EqualTo(operationsBefore));
            Assert.That(operationsAfter.Select(row => row.Id), Is.EqualTo(new[] { operationB.Id, operationC.Id }));
        });
        Assert.Multiple(() =>
        {
            var afterA1 = entriesAfter.Single(row => row.Id == itemA1.Id);
            var afterA2 = entriesAfter.Single(row => row.Id == itemA2.Id);
            Assert.That(afterA1.TrashOperationId, Is.Null);
            Assert.That(afterA2.TrashOperationId, Is.Null);
            Assert.That(afterA1.LifecycleStatus, Is.EqualTo("PURGED"));
            Assert.That(afterA2.LifecycleStatus, Is.EqualTo("PURGED"));
            Assert.That(afterA1.PurgedAt, Is.EqualTo(entriesBefore.Single(row => row.Id == itemA1.Id).PurgedAt));
            Assert.That(afterA2.PurgedAt, Is.EqualTo(entriesBefore.Single(row => row.Id == itemA2.Id).PurgedAt));
            Assert.That(entriesAfter.Where(row => row.Id != itemA1.Id && row.Id != itemA2.Id),
                Is.EqualTo(entriesBefore.Where(row => row.Id != itemA1.Id && row.Id != itemA2.Id)));
        });

        await using (var rerunScope = database.CreateScope())
        {
            await using var transaction = await rerunScope.Context.Database.BeginTransactionAsync();
            AssertSuccess(await rerunScope.PurgedContent.DeleteCompletedOperationsAsync(t));
            AssertSuccess(await rerunScope.UnitOfWork.SaveChangesAsync());
            await transaction.CommitAsync();
        }
        var finalEntries = await ReadReferencesAsync(sql, referencedIds);
        var finalOperations = (await data.ReadOperationRowsAsync()).OrderBy(row => row.Id).ToArray();
        Assert.Multiple(() =>
        {
            Assert.That(finalEntries, Is.EqualTo(entriesAfter));
            Assert.That(finalOperations, Is.EqualTo(operationsAfter));
        });
    }

    [Test]
    [Property("CaseId", "RP-80-DB-03")]
    public async Task DeleteCompletedOperationsAsync_ShouldMakeCleanupVisibleInTransactionAndRollback()
    {
        var t = FolderRepositoryTestDatabase.CreatedAt;
        var created = t.AddHours(-5);
        var item = await database.InsertFileAsync(
            database.MountId, null, "item.txt", status: ContentLifecycleStatus.Purged,
            createdAt: created, trashedAt: t.AddHours(-2), purgedAt: t.AddHours(-1));
        var operation = await SeedCompletedOperationAsync(t, created, item, TrashOperationType.Purge);
        await data.SetStatesAsync(ContentLifecycleStatus.Purged, operation, [item],
            trashedAt: t.AddHours(-2), purgedAt: t.AddHours(-1));
        var operationBefore = await data.ReadOperationAsync(operation.Id);
        await using var sql = await database.OpenConnectionAsync();
        var entryBefore = (await ReadReferencesAsync(sql, [item.Id])).Single();

        await using (var scope = database.CreateScope())
        {
            await using var transaction = await scope.Context.Database.BeginTransactionAsync();
            AssertSuccess(await scope.PurgedContent.DeleteCompletedOperationsAsync(t));
            AssertSuccess(await scope.UnitOfWork.SaveChangesAsync());
            var operationCount = (await scope.QuerySqlAsync<long>(
                "SELECT COUNT(*)::bigint AS \"Value\" FROM trash_operations WHERE id = @Id",
                new { operation.Id })).Single();
            var referenceCleared = (await scope.QuerySqlAsync<bool>(
                "SELECT (trash_operation_id IS NULL) AS \"Value\" FROM directory_entries WHERE id = @Id",
                new { item.Id })).Single();
            Assert.Multiple(() =>
            {
                Assert.That(operationCount, Is.Zero);
                Assert.That(referenceCleared, Is.True);
            });
            await transaction.RollbackAsync();
        }

        Assert.That(await data.ReadOperationAsync(operation.Id), Is.EqualTo(operationBefore));
        Assert.That((await ReadReferencesAsync(sql, [item.Id])).Single(), Is.EqualTo(entryBefore));
    }

    [Test]
    [Property("CaseId", "RP-80-DB-04")]
    public async Task DeleteCompletedOperationsAsync_WithoutActiveTransaction_ShouldThrowWithoutChanges()
    {
        var t = FolderRepositoryTestDatabase.CreatedAt;
        var created = t.AddHours(-5);
        var item = await database.InsertFileAsync(
            database.MountId, null, "item.txt", status: ContentLifecycleStatus.Purged,
            createdAt: created, trashedAt: t.AddHours(-2), purgedAt: t.AddHours(-1));
        var operation = await SeedCompletedOperationAsync(t, created, item, TrashOperationType.Purge);
        await data.SetStatesAsync(ContentLifecycleStatus.Purged, operation, [item],
            trashedAt: t.AddHours(-2), purgedAt: t.AddHours(-1));
        var operationBefore = await data.ReadOperationAsync(operation.Id);
        await using var sql = await database.OpenConnectionAsync();
        var entryBefore = (await ReadReferencesAsync(sql, [item.Id])).Single();
        await using var scope = database.CreateScope();
        Assert.That(scope.Context.Database.CurrentTransaction, Is.Null);

        Assert.ThrowsAsync<InvalidOperationException>(
            async () => await scope.PurgedContent.DeleteCompletedOperationsAsync(t));

        Assert.That(await data.ReadOperationAsync(operation.Id), Is.EqualTo(operationBefore));
        Assert.That((await ReadReferencesAsync(sql, [item.Id])).Single(), Is.EqualTo(entryBefore));
    }

    [Test]
    [Property("CaseId", "RP-81-DB-01")]
    public async Task DeleteExpiredContentAsync_ShouldDeleteOnlyExpiredPurgedItemsInclusively()
    {
        var t = FolderRepositoryTestDatabase.CreatedAt;
        var created = t.AddHours(-5);
        var trashedAt = t.AddHours(-2);
        var fileA = await database.InsertFileAsync(
            database.MountId, null, "A.txt", status: ContentLifecycleStatus.Purged,
            createdAt: created, trashedAt: trashedAt, purgedAt: t.AddTicks(-10));
        var fileB = await database.InsertFileAsync(
            database.MountId, null, "B.txt", status: ContentLifecycleStatus.Purged,
            createdAt: created, trashedAt: trashedAt, purgedAt: t);
        var fileC = await database.InsertFileAsync(
            database.MountId, null, "C.txt", status: ContentLifecycleStatus.Purged,
            createdAt: created, trashedAt: trashedAt, purgedAt: t.AddTicks(10));
        var trashedFile = await database.InsertFileAsync(
            database.MountId, null, "trashed.txt", status: ContentLifecycleStatus.Trashed,
            createdAt: created, trashedAt: trashedAt);
        var purgingFile = await database.InsertFileAsync(
            database.MountId, null, "purging.txt", status: ContentLifecycleStatus.Purging,
            createdAt: created, trashedAt: trashedAt);

        await using (var scope = database.CreateScope())
        {
            await using var transaction = await scope.Context.Database.BeginTransactionAsync();
            AssertSuccess(await scope.PurgedContent.DeleteExpiredContentAsync(t));
            AssertSuccess(await scope.UnitOfWork.SaveChangesAsync());
            await transaction.CommitAsync();
        }

        await using var sql = await database.OpenConnectionAsync();
        await Assert.MultipleAsync(async () =>
        {
            Assert.That(await CountRowAsync(sql, "files", fileA.Id), Is.Zero);
            Assert.That(await CountRowAsync(sql, "directory_entries", fileA.Id), Is.Zero);
            Assert.That(await CountRowAsync(sql, "files", fileB.Id), Is.Zero);
            Assert.That(await CountRowAsync(sql, "directory_entries", fileB.Id), Is.Zero);
            Assert.That(await CountRowAsync(sql, "files", fileC.Id), Is.EqualTo(1));
            Assert.That(await CountRowAsync(sql, "directory_entries", fileC.Id), Is.EqualTo(1));
            Assert.That(await CountRowAsync(sql, "files", trashedFile.Id), Is.EqualTo(1));
            Assert.That(await CountRowAsync(sql, "files", purgingFile.Id), Is.EqualTo(1));
            Assert.That(await CountRowAsync(sql, "directory_entries", trashedFile.Id), Is.EqualTo(1));
            Assert.That(await CountRowAsync(sql, "directory_entries", purgingFile.Id), Is.EqualTo(1));
        });

        await using (var rerunScope = database.CreateScope())
        {
            await using var transaction = await rerunScope.Context.Database.BeginTransactionAsync();
            AssertSuccess(await rerunScope.PurgedContent.DeleteExpiredContentAsync(t));
            AssertSuccess(await rerunScope.UnitOfWork.SaveChangesAsync());
            await transaction.CommitAsync();
        }
        await Assert.MultipleAsync(async () =>
        {
            Assert.That(await CountRowAsync(sql, "files", fileA.Id), Is.Zero);
            Assert.That(await CountRowAsync(sql, "files", fileB.Id), Is.Zero);
            Assert.That(await CountRowAsync(sql, "files", fileC.Id), Is.EqualTo(1));
            Assert.That(await CountRowAsync(sql, "files", trashedFile.Id), Is.EqualTo(1));
            Assert.That(await CountRowAsync(sql, "files", purgingFile.Id), Is.EqualTo(1));
        });
    }

    [Test]
    [Property("CaseId", "RP-81-DB-02")]
    public async Task DeleteExpiredContentAsync_ShouldDeleteDependentsSubtreeAndPreserveSharedRows()
    {
        var t = FolderRepositoryTestDatabase.CreatedAt;
        var created = t.AddHours(-5);
        var root = await database.InsertFolderAsync(
            database.MountId, null, "R", status: ContentLifecycleStatus.Purged,
            createdAt: created, trashedAt: t.AddHours(-2), purgedAt: t.AddTicks(-10));
        var folderS = await database.InsertFolderAsync(
            database.MountId, root.Id, "S", status: ContentLifecycleStatus.Purged,
            createdAt: created, trashedAt: t.AddHours(-2), purgedAt: t.AddTicks(-10));
        var fileF = await database.InsertFileAsync(
            database.MountId, folderS.Id, "F.txt", status: ContentLifecycleStatus.Purged,
            createdAt: created, trashedAt: t.AddHours(-2), purgedAt: t.AddTicks(-10));
        var fileG = await database.InsertFileAsync(
            database.MountId, null, "G.txt", createdAt: created);
        await database.InsertFileAnalysisAsync(
            fileF.Id, FileAnalysisType.Metadata, FileAnalysisStatus.Completed,
            createdAt: t.AddHours(-4), executionSequence: 1, resultJson: "{}",
            startedAt: t.AddHours(-4), completedAt: t.AddHours(-3));
        var latestMetadata = await database.InsertFileAnalysisAsync(
            fileF.Id, FileAnalysisType.Metadata, FileAnalysisStatus.Completed,
            createdAt: t.AddHours(-3), executionSequence: 2, resultJson: "{}",
            startedAt: t.AddHours(-3), completedAt: t.AddHours(-2));
        var thumbnail = await database.InsertFileAnalysisAsync(
            fileF.Id, FileAnalysisType.Thumbnail, FileAnalysisStatus.Completed,
            createdAt: t.AddHours(-3), executionSequence: 1, resultJson: "{}",
            startedAt: t.AddHours(-3), completedAt: t.AddHours(-2));
        await data.SetAnalysisPointersAsync(fileF.Id, latestMetadata, thumbnail);
        var gAnalysis = await database.InsertFileAnalysisAsync(
            fileG.Id, FileAnalysisType.Metadata, FileAnalysisStatus.Completed,
            createdAt: t.AddHours(-3), executionSequence: 1, resultJson: "{}",
            startedAt: t.AddHours(-3), completedAt: t.AddHours(-2));
        await data.SetAnalysisPointersAsync(fileG.Id, gAnalysis, null);
        var sharedTag = await data.InsertTagAsync(SpaceId, "Shared");
        var detachedTag = await data.InsertTagAsync(SpaceId, "Detached");
        await data.InsertFileTagAsync(fileF.Id, sharedTag.Id);
        await data.InsertFileTagAsync(fileF.Id, detachedTag.Id, createdAt: t.AddHours(-4), deletedAt: t.AddHours(-3));
        await data.InsertFileTagAsync(fileG.Id, sharedTag.Id);
        var seededOutbox = await data.InsertOutboxAsync("TrashOperationRequested", t);
        await using var sql = await database.OpenConnectionAsync();
        await sql.ExecuteAsync("""
            UPDATE spaces
            SET storage_used_bytes = 5000, storage_reserved_bytes = 1000, updated_at = @Time
            WHERE id = @SpaceId
            """, new { Time = t, SpaceId });
        var spaceBefore = await ReadSpaceUsageAsync(sql);
        var outboxBefore = await ReadOutboxStateAsync(sql, seededOutbox.Id);
        var gRowsBefore = await FileRepositoryAssertions.ReadRowsAsync(sql, fileG.Id);
        var gAnalysesBefore = await ReadAnalysisIdsAsync(sql, fileG.Id);
        var gTagsBefore = await ReadFileTagStatesAsync(sql, fileG.Id);
        var tagsBefore = await ReadTagStatesAsync(sql, sharedTag.Id, detachedTag.Id);

        await using (var scope = database.CreateScope())
        {
            await using var transaction = await scope.Context.Database.BeginTransactionAsync();
            AssertSuccess(await scope.PurgedContent.DeleteExpiredContentAsync(t));
            AssertSuccess(await scope.UnitOfWork.SaveChangesAsync());
            await transaction.CommitAsync();
        }

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(await CountRowAsync(sql, "file_analyses", "file_id", fileF.Id), Is.Zero);
            Assert.That(await CountRowAsync(sql, "file_tags", "file_id", fileF.Id), Is.Zero);
            Assert.That(await CountRowAsync(sql, "files", fileF.Id), Is.Zero);
            Assert.That(await CountRowAsync(sql, "folders", folderS.Id), Is.Zero);
            Assert.That(await CountRowAsync(sql, "folders", root.Id), Is.Zero);
            Assert.That(await CountRowAsync(sql, "directory_entries", fileF.Id), Is.Zero);
            Assert.That(await CountRowAsync(sql, "directory_entries", folderS.Id), Is.Zero);
            Assert.That(await CountRowAsync(sql, "directory_entries", root.Id), Is.Zero);
        });
        await Assert.MultipleAsync(async () =>
        {
            Assert.That(await FileRepositoryAssertions.ReadRowsAsync(sql, fileG.Id), Is.EqualTo(gRowsBefore));
            Assert.That(await ReadAnalysisIdsAsync(sql, fileG.Id), Is.EqualTo(gAnalysesBefore));
            Assert.That(await ReadFileTagStatesAsync(sql, fileG.Id), Is.EqualTo(gTagsBefore));
            Assert.That(await ReadTagStatesAsync(sql, sharedTag.Id, detachedTag.Id), Is.EqualTo(tagsBefore));
            Assert.That(await ReadSpaceUsageAsync(sql), Is.EqualTo(spaceBefore));
            Assert.That(await ReadOutboxStateAsync(sql, seededOutbox.Id), Is.EqualTo(outboxBefore));
            Assert.That(await CountRowsAsync(sql, "outbox_events"), Is.EqualTo(1));
        });
    }

    [Test]
    [Property("CaseId", "RP-81-DB-03")]
    public async Task DeleteExpiredContentAsync_ShouldDeleteDeletableChildAndPreserveProtectedSubtree()
    {
        var t = FolderRepositoryTestDatabase.CreatedAt;
        var created = t.AddHours(-5);
        var root = await database.InsertFolderAsync(
            database.MountId, null, "R", status: ContentLifecycleStatus.Purged,
            createdAt: created, trashedAt: t.AddHours(-2), purgedAt: t.AddTicks(-10));
        var protectedFile = await database.InsertFileAsync(
            database.MountId, root.Id, "protected.txt", status: ContentLifecycleStatus.Purged,
            createdAt: created, trashedAt: t.AddHours(-2), purgedAt: t.AddHours(-1));
        var retainedChild = await database.InsertFileAsync(
            database.MountId, root.Id, "retained.txt", status: ContentLifecycleStatus.Purged,
            createdAt: created, trashedAt: t.AddHours(-2), purgedAt: t.AddTicks(10));
        var deletableFile = await database.InsertFileAsync(
            database.MountId, root.Id, "deletable.txt", status: ContentLifecycleStatus.Purged,
            createdAt: created, trashedAt: t.AddHours(-2), purgedAt: t.AddTicks(-10));
        var failedOperation = await data.InsertOperationAsync(
            TrashOperationType.Purge, protectedFile, TrashOperationStatus.Failed,
            createdAt: created, updatedAt: t.AddHours(-1), startedAt: t.AddHours(-1),
            completedAt: t.AddHours(-1), attempt: 1);
        await data.SetStatesAsync(ContentLifecycleStatus.Purged, failedOperation, [protectedFile],
            trashedAt: t.AddHours(-2), purgedAt: t.AddHours(-1));
        var protectedTag = await data.InsertTagAsync(SpaceId, "Protected");
        await SeedAnalysisAndPointersAsync(protectedFile.Id, 1);
        await SeedAnalysisAndPointersAsync(retainedChild.Id, 1);
        await data.InsertFileTagAsync(protectedFile.Id, protectedTag.Id);
        await data.InsertFileTagAsync(retainedChild.Id, protectedTag.Id);
        var operationBefore = await data.ReadOperationAsync(failedOperation.Id);
        await using var sql = await database.OpenConnectionAsync();
        var protectedRowsBefore = await FileRepositoryAssertions.ReadRowsAsync(sql, protectedFile.Id);
        var retainedRowsBefore = await FileRepositoryAssertions.ReadRowsAsync(sql, retainedChild.Id);
        var protectedAnalysesBefore = await ReadAnalysisIdsAsync(sql, protectedFile.Id);
        var retainedAnalysesBefore = await ReadAnalysisIdsAsync(sql, retainedChild.Id);
        var protectedTagsBefore = await ReadFileTagStatesAsync(sql, protectedFile.Id);
        var retainedTagsBefore = await ReadFileTagStatesAsync(sql, retainedChild.Id);
        var entryBefore = await ReadReferencesAsync(sql, [root.Id, protectedFile.Id, retainedChild.Id]);

        await using (var scope = database.CreateScope())
        {
            await using var transaction = await scope.Context.Database.BeginTransactionAsync();
            AssertSuccess(await scope.PurgedContent.DeleteCompletedOperationsAsync(t));
            AssertSuccess(await scope.PurgedContent.DeleteExpiredContentAsync(t));
            AssertSuccess(await scope.UnitOfWork.SaveChangesAsync());
            await transaction.CommitAsync();
        }

        Assert.That(await data.ReadOperationAsync(failedOperation.Id), Is.EqualTo(operationBefore));
        await Assert.MultipleAsync(async () =>
        {
            Assert.That(await CountRowAsync(sql, "files", deletableFile.Id), Is.Zero);
            Assert.That(await CountRowAsync(sql, "directory_entries", deletableFile.Id), Is.Zero);
            Assert.That(await CountRowAsync(sql, "files", protectedFile.Id), Is.EqualTo(1));
            Assert.That(await CountRowAsync(sql, "files", retainedChild.Id), Is.EqualTo(1));
            Assert.That(await CountRowAsync(sql, "folders", root.Id), Is.EqualTo(1));
            Assert.That(await CountRowAsync(sql, "directory_entries", root.Id), Is.EqualTo(1));
            Assert.That(await CountRowAsync(sql, "directory_entries", protectedFile.Id), Is.EqualTo(1));
            Assert.That(await CountRowAsync(sql, "directory_entries", retainedChild.Id), Is.EqualTo(1));
        });
        await Assert.MultipleAsync(async () =>
        {
            Assert.That(await FileRepositoryAssertions.ReadRowsAsync(sql, protectedFile.Id), Is.EqualTo(protectedRowsBefore));
            Assert.That(await FileRepositoryAssertions.ReadRowsAsync(sql, retainedChild.Id), Is.EqualTo(retainedRowsBefore));
            Assert.That(await ReadAnalysisIdsAsync(sql, protectedFile.Id), Is.EqualTo(protectedAnalysesBefore));
            Assert.That(await ReadAnalysisIdsAsync(sql, retainedChild.Id), Is.EqualTo(retainedAnalysesBefore));
            Assert.That(await ReadFileTagStatesAsync(sql, protectedFile.Id), Is.EqualTo(protectedTagsBefore));
            Assert.That(await ReadFileTagStatesAsync(sql, retainedChild.Id), Is.EqualTo(retainedTagsBefore));
            Assert.That(await ReadReferencesAsync(sql, [root.Id, protectedFile.Id, retainedChild.Id]),
                Is.EqualTo(entryBefore));
        });
    }

    [TestCase(true)]
    [TestCase(false)]
    [Property("CaseId", "RP-81-DB-04")]
    public async Task DeleteExpiredContentAsync_InTr09Order_ShouldCommitOrRollBackAllCleanupSteps(bool commit)
    {
        var t = FolderRepositoryTestDatabase.CreatedAt;
        var created = t.AddHours(-5);
        var file = await database.InsertFileAsync(
            database.MountId, null, "shared.txt", status: ContentLifecycleStatus.Purged,
            createdAt: created, trashedAt: t.AddHours(-2), purgedAt: t.AddTicks(-10));
        var operation = await SeedCompletedOperationAsync(t.AddTicks(-10), created, file, TrashOperationType.Purge);
        await data.SetStatesAsync(ContentLifecycleStatus.Purged, operation, [file],
            trashedAt: t.AddHours(-2), purgedAt: t.AddTicks(-10));
        var link = await data.InsertShareLinkAsync(file, createdAt: created, updatedAt: created);
        var operationBefore = await data.ReadOperationAsync(operation.Id);
        await using var sql = await database.OpenConnectionAsync();
        var entryBefore = (await ReadReferencesAsync(sql, [file.Id])).Single();
        var fileRowsBefore = await FileRepositoryAssertions.ReadRowsAsync(sql, file.Id);
        var linkBefore = await ReadShareLinkStateAsync(sql, link.Id);

        await using (var scope = database.CreateScope())
        {
            await using var transaction = await scope.Context.Database.BeginTransactionAsync();
            AssertSuccess(await scope.PurgedContent.DeleteCompletedOperationsAsync(t));
            AssertSuccess(await scope.ShareLinkCleaner.DeleteForPurgedContentAsync(t));
            AssertSuccess(await scope.PurgedContent.DeleteExpiredContentAsync(t));
            AssertSuccess(await scope.UnitOfWork.SaveChangesAsync());
            if (commit)
            {
                await transaction.CommitAsync();
            }
            else
            {
                await transaction.RollbackAsync();
            }
        }

        if (commit)
        {
            await Assert.MultipleAsync(async () =>
            {
                Assert.That(await CountRowAsync(sql, "trash_operations", operation.Id), Is.Zero);
                Assert.That(await CountRowAsync(sql, "share_links", link.Id), Is.Zero);
                Assert.That(await CountRowAsync(sql, "files", file.Id), Is.Zero);
                Assert.That(await CountRowAsync(sql, "directory_entries", file.Id), Is.Zero);
            });
        }
        else
        {
            await Assert.MultipleAsync(async () =>
            {
                Assert.That(await data.ReadOperationAsync(operation.Id), Is.EqualTo(operationBefore));
                Assert.That((await ReadReferencesAsync(sql, [file.Id])).Single(), Is.EqualTo(entryBefore));
                Assert.That(await FileRepositoryAssertions.ReadRowsAsync(sql, file.Id), Is.EqualTo(fileRowsBefore));
                Assert.That(await ReadShareLinkStateAsync(sql, link.Id), Is.EqualTo(linkBefore));
            });
        }
    }

    [Test]
    [Property("CaseId", "RP-81-DB-05")]
    public async Task DeleteExpiredContentAsync_WithoutActiveTransaction_ShouldThrowWithoutChanges()
    {
        var t = FolderRepositoryTestDatabase.CreatedAt;
        var created = t.AddHours(-5);
        var file = await database.InsertFileAsync(
            database.MountId, null, "item.txt", status: ContentLifecycleStatus.Purged,
            createdAt: created, trashedAt: t.AddHours(-2), purgedAt: t.AddTicks(-10));
        await SeedAnalysisAndPointersAsync(file.Id, 1);
        var tag = await data.InsertTagAsync(SpaceId, "Item");
        await data.InsertFileTagAsync(file.Id, tag.Id);
        await using var sql = await database.OpenConnectionAsync();
        var rowsBefore = await FileRepositoryAssertions.ReadRowsAsync(sql, file.Id);
        var analysesBefore = await ReadAnalysisIdsAsync(sql, file.Id);
        var tagsBefore = await ReadFileTagStatesAsync(sql, file.Id);
        await using var scope = database.CreateScope();
        Assert.That(scope.Context.Database.CurrentTransaction, Is.Null);

        Assert.ThrowsAsync<InvalidOperationException>(
            async () => await scope.PurgedContent.DeleteExpiredContentAsync(t));

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(await FileRepositoryAssertions.ReadRowsAsync(sql, file.Id), Is.EqualTo(rowsBefore));
            Assert.That(await ReadAnalysisIdsAsync(sql, file.Id), Is.EqualTo(analysesBefore));
            Assert.That(await ReadFileTagStatesAsync(sql, file.Id), Is.EqualTo(tagsBefore));
            Assert.That(await CountRowAsync(sql, "directory_entries", file.Id), Is.EqualTo(1));
        });
    }

    [Test]
    [Property("CaseId", "RP-81-DB-06")]
    public async Task DeleteExpiredContentAsync_ShouldDeleteExpiredChildEvenWhenParentIsRetained()
    {
        var t = FolderRepositoryTestDatabase.CreatedAt;
        var created = t.AddHours(-5);
        var activeParent = await database.InsertFolderAsync(
            database.MountId, null, "P", createdAt: created);
        var retainedParent = await database.InsertFolderAsync(
            database.MountId, null, "Q", status: ContentLifecycleStatus.Purged,
            createdAt: created, trashedAt: t.AddHours(-2), purgedAt: t.AddTicks(10));
        var expiredUnderActive = await database.InsertFileAsync(
            database.MountId, activeParent.Id, "A.txt", status: ContentLifecycleStatus.Purged,
            createdAt: created, trashedAt: t.AddHours(-2), purgedAt: t.AddTicks(-10));
        var expiredUnderRetained = await database.InsertFileAsync(
            database.MountId, retainedParent.Id, "B.txt", status: ContentLifecycleStatus.Purged,
            createdAt: created, trashedAt: t.AddHours(-2), purgedAt: t.AddTicks(-10));
        await using var sql = await database.OpenConnectionAsync();
        var activeParentBefore = await FolderRepositoryAssertions.ReadEntryAsync(sql, activeParent.Id);
        var retainedParentBefore = await FolderRepositoryAssertions.ReadEntryAsync(sql, retainedParent.Id);

        await using (var scope = database.CreateScope())
        {
            await using var transaction = await scope.Context.Database.BeginTransactionAsync();
            AssertSuccess(await scope.PurgedContent.DeleteExpiredContentAsync(t));
            AssertSuccess(await scope.UnitOfWork.SaveChangesAsync());
            await transaction.CommitAsync();
        }

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(await CountRowAsync(sql, "files", expiredUnderActive.Id), Is.Zero);
            Assert.That(await CountRowAsync(sql, "directory_entries", expiredUnderActive.Id), Is.Zero);
            Assert.That(await CountRowAsync(sql, "files", expiredUnderRetained.Id), Is.Zero);
            Assert.That(await CountRowAsync(sql, "directory_entries", expiredUnderRetained.Id), Is.Zero);
            Assert.That(await CountRowAsync(sql, "folders", activeParent.Id), Is.EqualTo(1));
            Assert.That(await CountRowAsync(sql, "folders", retainedParent.Id), Is.EqualTo(1));
            Assert.That(await FolderRepositoryAssertions.ReadEntryAsync(sql, activeParent.Id),
                Is.EqualTo(activeParentBefore));
            Assert.That(await FolderRepositoryAssertions.ReadEntryAsync(sql, retainedParent.Id),
                Is.EqualTo(retainedParentBefore));
        });
    }

    [Test]
    [Property("CaseId", "RP-81-DB-07")]
    public async Task DeleteExpiredContentAsync_ShouldRetainWholePathAboveProtectedDescendantAndLinkedTargets()
    {
        var t = FolderRepositoryTestDatabase.CreatedAt;
        var created = t.AddHours(-5);
        var trashedAt = t.AddHours(-2);
        var expiredAt = t.AddTicks(-10);
        var root = await database.InsertFolderAsync(
            database.MountId, null, "R", status: ContentLifecycleStatus.Purged,
            createdAt: created, trashedAt: trashedAt, purgedAt: expiredAt);
        var middle = await database.InsertFolderAsync(
            database.MountId, root.Id, "S", status: ContentLifecycleStatus.Purged,
            createdAt: created, trashedAt: trashedAt, purgedAt: expiredAt);
        var expiredFile = await database.InsertFileAsync(
            database.MountId, middle.Id, "F.txt", status: ContentLifecycleStatus.Purged,
            createdAt: created, trashedAt: trashedAt, purgedAt: expiredAt);
        var retainedFile = await database.InsertFileAsync(
            database.MountId, middle.Id, "G.txt", status: ContentLifecycleStatus.Purged,
            createdAt: created, trashedAt: trashedAt, purgedAt: t.AddTicks(10));
        var linkedFolder = await database.InsertFolderAsync(
            database.MountId, null, "X", status: ContentLifecycleStatus.Purged,
            createdAt: created, trashedAt: trashedAt, purgedAt: expiredAt);
        var retainedLink = await data.InsertShareLinkAsync(retainedFile, createdAt: created);
        var expiredLink = await data.InsertShareLinkAsync(linkedFolder, createdAt: created);
        await using var sql = await database.OpenConnectionAsync();
        long[] keptIds = [root.Id, middle.Id, retainedFile.Id];
        var keptBefore = await ReadReferencesAsync(sql, keptIds);
        var retainedLinkBefore = await ReadShareLinkStateAsync(sql, retainedLink.Id);

        await using (var scope = database.CreateScope())
        {
            await using var transaction = await scope.Context.Database.BeginTransactionAsync();
            AssertSuccess(await scope.PurgedContent.DeleteExpiredContentAsync(t));
            await transaction.CommitAsync();
        }

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(await CountRowAsync(sql, "directory_entries", expiredFile.Id), Is.Zero);
            Assert.That(await CountRowAsync(sql, "folders", linkedFolder.Id), Is.EqualTo(1));
            Assert.That(await CountRowAsync(sql, "share_links", expiredLink.Id), Is.EqualTo(1));
            Assert.That(await ReadReferencesAsync(sql, keptIds), Is.EqualTo(keptBefore));
        });

        await using (var scope = database.CreateScope())
        {
            await using var transaction = await scope.Context.Database.BeginTransactionAsync();
            AssertSuccess(await scope.ShareLinkCleaner.DeleteForPurgedContentAsync(t));
            AssertSuccess(await scope.PurgedContent.DeleteExpiredContentAsync(t));
            await transaction.CommitAsync();
        }

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(await CountRowAsync(sql, "share_links", expiredLink.Id), Is.Zero);
            Assert.That(await CountRowAsync(sql, "folders", linkedFolder.Id), Is.Zero);
            Assert.That(await CountRowAsync(sql, "directory_entries", linkedFolder.Id), Is.Zero);
            Assert.That(await ReadReferencesAsync(sql, keptIds), Is.EqualTo(keptBefore));
            Assert.That(await ReadShareLinkStateAsync(sql, retainedLink.Id), Is.EqualTo(retainedLinkBefore));
        });
    }

    private async Task<SeededOperation> SeedCompletedOperationAsync(
        DateTimeOffset completedAt,
        DateTimeOffset createdAt,
        SeededEntry? target = null,
        TrashOperationType type = TrashOperationType.Trash)
    {
        var entry = target ?? await database.InsertFileAsync(
            database.MountId, null, $"completed-{Guid.NewGuid():N}.txt", createdAt: createdAt);
        return await data.InsertOperationAsync(
            type, entry, TrashOperationStatus.Completed,
            createdAt: createdAt, updatedAt: completedAt, startedAt: completedAt, completedAt: completedAt);
    }

    private async Task SeedAnalysisAndPointersAsync(long fileId, int sequence)
    {
        var created = FolderRepositoryTestDatabase.CreatedAt.AddHours(-4);
        var metadata = await database.InsertFileAnalysisAsync(
            fileId, FileAnalysisType.Metadata, FileAnalysisStatus.Completed,
            createdAt: created, executionSequence: sequence, resultJson: "{}",
            startedAt: created, completedAt: created.AddMinutes(1));
        var thumbnail = await database.InsertFileAnalysisAsync(
            fileId, FileAnalysisType.Thumbnail, FileAnalysisStatus.Completed,
            createdAt: created, executionSequence: sequence, resultJson: "{}",
            startedAt: created, completedAt: created.AddMinutes(1));
        await data.SetAnalysisPointersAsync(fileId, metadata, thumbnail);
    }

    private sealed record EntryReferenceRow(
        long Id,
        string LifecycleStatus,
        DateTimeOffset? TrashedAt,
        DateTimeOffset? PurgedAt,
        long? TrashOperationId);

    private sealed record FileTagStateRow(long Id, long TagId, DateTimeOffset? DeletedAt);

    private sealed record TagStateRow(
        long Id,
        Guid PublicId,
        string Name,
        string NormalizedName,
        string Status,
        long Version);

    private sealed record SpaceUsageRow(
        long UsedBytes,
        long ReservedBytes,
        long Version,
        DateTimeOffset UpdatedAt,
        string Status);

    private sealed record OutboxStateRow(
        long Id,
        Guid EventId,
        string EventType,
        string Status,
        string PayloadJson);

    private sealed record ShareLinkStateRow(
        long Id,
        Guid PublicId,
        long SpaceId,
        long MountId,
        string TargetType,
        long? FileId,
        long? FolderId,
        string Status,
        long Version,
        DateTimeOffset CreatedAt,
        DateTimeOffset UpdatedAt);

    private static async Task<IReadOnlyList<EntryReferenceRow>> ReadReferencesAsync(
        NpgsqlConnection sql, IEnumerable<long> ids)
    {
        var rows = await sql.QueryAsync("""
            SELECT id, lifecycle_status::text AS lifecycle_status, trashed_at, purged_at, trash_operation_id
            FROM directory_entries
            WHERE id = ANY(@Ids)
            ORDER BY id
            """, new { Ids = ids.ToArray() });
        return rows.Select(row => ToEntryReferenceRow((object)row)).AsList();
    }

    private static async Task<IReadOnlyList<long>> ReadAnalysisIdsAsync(NpgsqlConnection sql, long fileId) =>
        (await sql.QueryAsync<long>(
            "SELECT id FROM file_analyses WHERE file_id = @FileId ORDER BY id",
            new { FileId = fileId })).AsList();

    private static async Task<IReadOnlyList<FileTagStateRow>> ReadFileTagStatesAsync(
        NpgsqlConnection sql, long fileId)
    {
        var rows = await sql.QueryAsync("""
            SELECT id, tag_id, deleted_at
            FROM file_tags
            WHERE file_id = @FileId
            ORDER BY id
            """, new { FileId = fileId });
        return rows.Select(row => ToFileTagStateRow((object)row)).AsList();
    }

    private static async Task<IReadOnlyList<TagStateRow>> ReadTagStatesAsync(
        NpgsqlConnection sql, params long[] ids)
    {
        var rows = await sql.QueryAsync("""
            SELECT id, public_id, name, normalized_name, status::text AS status, version
            FROM tags
            WHERE id = ANY(@Ids)
            ORDER BY id
            """, new { Ids = ids });
        return rows.Select(row => ToTagStateRow((object)row)).AsList();
    }

    private static async Task<SpaceUsageRow> ReadSpaceUsageAsync(NpgsqlConnection sql)
    {
        object row = await sql.QuerySingleAsync("""
            SELECT storage_used_bytes, storage_reserved_bytes, version, updated_at, status::text AS status
            FROM spaces
            WHERE id = @SpaceId
            """, new { SpaceId });
        return ToSpaceUsageRow(row);
    }

    private static async Task<OutboxStateRow> ReadOutboxStateAsync(NpgsqlConnection sql, long id)
    {
        object row = await sql.QuerySingleAsync("""
            SELECT id, event_id, event_type, status::text AS status, payload_json::text AS payload_json
            FROM outbox_events
            WHERE id = @Id
            """, new { Id = id });
        return ToOutboxStateRow(row);
    }

    private static async Task<ShareLinkStateRow> ReadShareLinkStateAsync(NpgsqlConnection sql, long id)
    {
        object row = await sql.QuerySingleAsync("""
            SELECT id, public_id, space_id, mount_id, target_type::text AS target_type,
                   file_id, folder_id, status::text AS status, version, created_at, updated_at
            FROM share_links
            WHERE id = @Id
            """, new { Id = id });
        return ToShareLinkStateRow(row);
    }

    private static EntryReferenceRow ToEntryReferenceRow(object raw)
    {
        dynamic row = raw;
        return new(
            (long)row.id,
            (string)row.lifecycle_status,
            (DateTimeOffset?)row.trashed_at,
            (DateTimeOffset?)row.purged_at,
            (long?)row.trash_operation_id);
    }

    private static FileTagStateRow ToFileTagStateRow(object raw)
    {
        dynamic row = raw;
        return new((long)row.id, (long)row.tag_id, (DateTimeOffset?)row.deleted_at);
    }

    private static TagStateRow ToTagStateRow(object raw)
    {
        dynamic row = raw;
        return new(
            (long)row.id,
            (Guid)row.public_id,
            (string)row.name,
            (string)row.normalized_name,
            (string)row.status,
            (long)row.version);
    }

    private static SpaceUsageRow ToSpaceUsageRow(object raw)
    {
        dynamic row = raw;
        return new(
            (long)row.storage_used_bytes,
            (long)row.storage_reserved_bytes,
            (long)row.version,
            (DateTimeOffset)row.updated_at,
            (string)row.status);
    }

    private static OutboxStateRow ToOutboxStateRow(object raw)
    {
        dynamic row = raw;
        return new(
            (long)row.id,
            (Guid)row.event_id,
            (string)row.event_type,
            (string)row.status,
            (string)row.payload_json);
    }

    private static ShareLinkStateRow ToShareLinkStateRow(object raw)
    {
        dynamic row = raw;
        return new(
            (long)row.id,
            (Guid)row.public_id,
            (long)row.space_id,
            (long)row.mount_id,
            (string)row.target_type,
            (long?)row.file_id,
            (long?)row.folder_id,
            (string)row.status,
            (long)row.version,
            (DateTimeOffset)row.created_at,
            (DateTimeOffset)row.updated_at);
    }

    private static async Task<int> CountRowAsync(NpgsqlConnection sql, string table, long id) =>
        await sql.ExecuteScalarAsync<int>(
            $"SELECT COUNT(*)::int FROM {table} WHERE id = @Id", new { Id = id });

    private static async Task<int> CountRowAsync(NpgsqlConnection sql, string table, string column, long value) =>
        await sql.ExecuteScalarAsync<int>(
            $"SELECT COUNT(*)::int FROM {table} WHERE {column} = @Value", new { Value = value });

    private static async Task<int> CountRowsAsync(NpgsqlConnection sql, string table) =>
        await sql.ExecuteScalarAsync<int>($"SELECT COUNT(*)::int FROM {table}");
}
