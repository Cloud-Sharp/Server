using System.Text.Json.Nodes;
using CloudSharp.Core.Abstractions.Persistence.Trash;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.TrashOperations;
using CloudSharp.Core.UseCases.Contents;
using CloudSharp.Core.UseCases.Contents.Dtos;
using CloudSharp.Core.UseCases.Trash.Listings;
using CloudSharp.Infrastructure.Tests.Persistence.Repositories.Contents;
using Dapper;
using NUnit.Framework;
using static CloudSharp.Infrastructure.Tests.Persistence.Repositories.FolderRepositoryAssertions;
using static CloudSharp.Infrastructure.Tests.Persistence.Repositories.FolderRepositoryTestDatabase;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Trash;

/// <summary>RP-76 ITrashListReader의 PostgreSQL 계약이다.</summary>
[TestFixture]
[Category("Integration")]
[NonParallelizable]
public sealed class TrashListReaderIntegrationTests
{
    private readonly FolderRepositoryTestDatabase database = new("cloudsharp_trash_list_reader");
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
    [Explicit("Pending trash repository implementation.")]
    [Category("TrashRepositoryPendingContract")]
    [Property("CaseId", "RP-76-DB-01")]
    public async Task ReadPageAsync_ShouldListOnlyTrashRootsWithParentMetadata()
    {
        var created = FolderRepositoryTestDatabase.CreatedAt.AddHours(-6);
        var root = await database.InsertFolderAsync(database.MountId, null, "R", createdAt: created);
        var childFile = await database.InsertFileAsync(database.MountId, root.Id, "F", createdAt: created);
        var separate = await database.InsertFolderAsync(database.MountId, root.Id, "S", createdAt: created);
        var rootTrashedAt = FolderRepositoryTestDatabase.TrashedAt;
        var separateTrashedAt = FolderRepositoryTestDatabase.TrashedAt.AddHours(1);
        var rootOperation = await data.InsertOperationAsync(
            TrashOperationType.Trash, root, TrashOperationStatus.Completed);
        await data.InsertOperationAsync(
            TrashOperationType.Trash, separate, TrashOperationStatus.Completed);
        var separateOperation = await data.InsertOperationAsync(
            TrashOperationType.Trash, separate, TrashOperationStatus.Completed);
        await data.SetStatesAsync(ContentLifecycleStatus.Trashed, rootOperation, [root, childFile], trashedAt: rootTrashedAt);
        await data.SetStatesAsync(ContentLifecycleStatus.Trashed, separateOperation, [separate], trashedAt: separateTrashedAt);
        await using var scope = database.CreateScope();

        var page = RequireSuccess(await scope.TrashList.ReadPageAsync(
            SpaceId, database.MountId, null, 10, ContentEntryTypeFilter.All, TrashListSort.TrashedAt, true));

        Assert.Multiple(() =>
        {
            Assert.That(page.Items.Select(item => item.Target.PublicId),
                Is.EquivalentTo(new[] { root.PublicId!.Value, separate.PublicId!.Value }));
            Assert.That(page.Items.Select(item => item.Target.PublicId).Distinct().Count(), Is.EqualTo(2));
            Assert.That(page.Items.Select(item => item.Target.PublicId), Has.No.Member(childFile.PublicId!.Value));
            Assert.That(page.NextCursor, Is.Null);
        });
        var rootItem = page.Items.Single(item => item.Target.PublicId == root.PublicId!.Value);
        var separateItem = page.Items.Single(item => item.Target.PublicId == separate.PublicId!.Value);
        Assert.Multiple(() =>
        {
            Assert.That(rootItem.Target.Type, Is.EqualTo(ContentEntryType.Folder));
            Assert.That(rootItem.Name, Is.EqualTo("R"));
            Assert.That(rootItem.OriginalParentFolderId, Is.Null);
            Assert.That(rootItem.OriginalParentFolderPublicId, Is.Null);
            Assert.That(rootItem.SizeBytes, Is.Null);
            Assert.That(rootItem.TrashedAt, Is.EqualTo(rootTrashedAt));
            Assert.That(separateItem.Target.Type, Is.EqualTo(ContentEntryType.Folder));
            Assert.That(separateItem.Name, Is.EqualTo("S"));
            Assert.That(separateItem.OriginalParentFolderId, Is.EqualTo(root.Id));
            Assert.That(separateItem.OriginalParentFolderPublicId, Is.EqualTo(root.PublicId));
            Assert.That(separateItem.SizeBytes, Is.Null);
            Assert.That(separateItem.TrashedAt, Is.EqualTo(separateTrashedAt));
        });
    }

    [Test]
    [Explicit("Pending trash repository implementation.")]
    [Category("TrashRepositoryPendingContract")]
    [Property("CaseId", "RP-76-DB-02")]
    public async Task ReadPageAsync_ShouldApplyMountTypeAndLifecycleFilters()
    {
        var fileRoot = await SeedRootAsync(false, "file-root.txt", sizeBytes: 321);
        var folderRoot = await SeedRootAsync(true, "folder-root");
        var otherMountRoot = await SeedRootAsync(false, "other-mount.txt", mountId: database.OtherMountId);
        await database.InsertFileAsync(database.MountId, null, "active.txt");
        var trashing = await database.InsertFileAsync(database.MountId, null, "trashing.txt");
        var trashingOperation = await data.InsertOperationAsync(
            TrashOperationType.Trash, trashing, TrashOperationStatus.Completed);
        await data.SetStatesAsync(ContentLifecycleStatus.Trashing, trashingOperation, [trashing]);
        var restoring = await database.InsertFileAsync(database.MountId, null, "restoring.txt");
        var restoringOperation = await data.InsertOperationAsync(
            TrashOperationType.Trash, restoring, TrashOperationStatus.Completed);
        await data.SetStatesAsync(ContentLifecycleStatus.Restoring, restoringOperation, [restoring]);
        var purging = await database.InsertFileAsync(database.MountId, null, "purging.txt");
        var purgingOperation = await data.InsertOperationAsync(
            TrashOperationType.Trash, purging, TrashOperationStatus.Completed);
        await data.SetStatesAsync(ContentLifecycleStatus.Purging, purgingOperation, [purging]);
        var purged = await database.InsertFileAsync(database.MountId, null, "purged.txt");
        var purgedOperation = await data.InsertOperationAsync(
            TrashOperationType.Trash, purged, TrashOperationStatus.Completed);
        await data.SetStatesAsync(ContentLifecycleStatus.Purged, purgedOperation, [purged]);
        await using var scope = database.CreateScope();

        var files = RequireSuccess(await scope.TrashList.ReadPageAsync(
            SpaceId, database.MountId, null, 1, ContentEntryTypeFilter.File, TrashListSort.Name, false));
        var folders = RequireSuccess(await scope.TrashList.ReadPageAsync(
            SpaceId, database.MountId, null, 1, ContentEntryTypeFilter.Folder, TrashListSort.Name, false));
        var wrongSpaceFile = RequireSuccess(await scope.TrashList.ReadPageAsync(
            OtherSpaceId, database.MountId, null, 1, ContentEntryTypeFilter.File, TrashListSort.Name, false));
        var wrongSpaceFolder = RequireSuccess(await scope.TrashList.ReadPageAsync(
            OtherSpaceId, database.MountId, null, 1, ContentEntryTypeFilter.Folder, TrashListSort.Name, false));

        Assert.Multiple(() =>
        {
            Assert.That(files.Items, Has.Count.EqualTo(1));
            Assert.That(files.Items.Single().Target, Is.EqualTo(new CloudSharp.Core.UseCases.Trash.TrashTarget(
                ContentEntryType.File, fileRoot.Entry.PublicId!.Value)));
            Assert.That(files.Items.Single().SizeBytes, Is.EqualTo(321));
            Assert.That(files.Items.Single().Name, Is.EqualTo("file-root.txt"));
            Assert.That(files.NextCursor, Is.Null);
            Assert.That(folders.Items, Has.Count.EqualTo(1));
            Assert.That(folders.Items.Single().Target, Is.EqualTo(new CloudSharp.Core.UseCases.Trash.TrashTarget(
                ContentEntryType.Folder, folderRoot.Entry.PublicId!.Value)));
            Assert.That(folders.Items.Single().SizeBytes, Is.Null);
            Assert.That(folders.NextCursor, Is.Null);
            Assert.That(wrongSpaceFile.Items, Is.Empty);
            Assert.That(wrongSpaceFile.NextCursor, Is.Null);
            Assert.That(wrongSpaceFolder.Items, Is.Empty);
            Assert.That(wrongSpaceFolder.NextCursor, Is.Null);
        });
        Assert.That(files.Items.Select(item => item.Target.PublicId),
            Has.No.Member(otherMountRoot.Entry.PublicId!.Value));
    }

    [Test]
    [Explicit("Pending trash repository implementation.")]
    [Category("TrashRepositoryPendingContract")]
    [Property("CaseId", "RP-76-DB-03")]
    public async Task ReadPageAsync_ShouldSortFolderGroupBySizeAndPageAllEntries()
    {
        var folderA = await SeedRootAsync(true, "A", normalizedName: "A");
        var folderB = await SeedRootAsync(true, "B", normalizedName: "B");
        var fileX = await SeedRootAsync(false, "X", normalizedName: "X", sizeBytes: 10);
        var fileY = await SeedRootAsync(false, "Y", normalizedName: "Y", sizeBytes: 2);
        await using var scope = database.CreateScope();

        var ascPages = await CollectPagesAsync(scope, ContentEntryTypeFilter.All, TrashListSort.Size, false, 1);
        var descPages = await CollectPagesAsync(scope, ContentEntryTypeFilter.All, TrashListSort.Size, true, 1);
        var asc = ascPages.SelectMany(page => page.Items).ToArray();
        var desc = descPages.SelectMany(page => page.Items).ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(asc.Select(item => item.Target.PublicId), Is.EqualTo(new[]
            {
                folderA.Entry.PublicId!.Value,
                folderB.Entry.PublicId!.Value,
                fileY.Entry.PublicId!.Value,
                fileX.Entry.PublicId!.Value,
            }));
            Assert.That(desc.Select(item => item.Target.PublicId), Is.EqualTo(new[]
            {
                folderB.Entry.PublicId!.Value,
                folderA.Entry.PublicId!.Value,
                fileX.Entry.PublicId!.Value,
                fileY.Entry.PublicId!.Value,
            }));
            Assert.That(asc.Select(item => item.SizeBytes), Is.EqualTo(new long?[] { null, null, 2, 10 }));
            Assert.That(ascPages, Has.Count.EqualTo(4));
            Assert.That(descPages, Has.Count.EqualTo(4));
            Assert.That(ascPages[^1].NextCursor, Is.Null);
            Assert.That(descPages[^1].NextCursor, Is.Null);
        });
    }

    [TestCase(TrashListSort.Name, false)]
    [TestCase(TrashListSort.Name, true)]
    [TestCase(TrashListSort.Size, false)]
    [TestCase(TrashListSort.Size, true)]
    [TestCase(TrashListSort.TrashedAt, false)]
    [TestCase(TrashListSort.TrashedAt, true)]
    [Explicit("Pending trash repository implementation.")]
    [Category("TrashRepositoryPendingContract")]
    [Property("CaseId", "RP-76-DB-04")]
    public async Task ReadPageAsync_ShouldContinueAfterRestoredBoundaryWithItemPublicIdTieBreak(
        TrashListSort sort,
        bool descending)
    {
        var trashedAt = FolderRepositoryTestDatabase.TrashedAt;
        var created = FolderRepositoryTestDatabase.CreatedAt.AddHours(-6);
        var parents = new List<SeededEntry>();
        for (var index = 0; index < 3; index++)
        {
            parents.Add(await database.InsertFolderAsync(database.MountId, null, $"parent-{index}", createdAt: created));
        }

        var fileA = await database.InsertFileAsync(
            database.MountId, parents[0].Id, "same.txt", sizeBytes: 100, createdAt: created, publicId: PublicId(10));
        var fileB = await database.InsertFileAsync(
            database.MountId, parents[1].Id, "same.txt", sizeBytes: 100, createdAt: created, publicId: PublicId(20));
        var fileC = await database.InsertFileAsync(
            database.MountId, parents[2].Id, "same.txt", sizeBytes: 100, createdAt: created, publicId: PublicId(30));
        var operationA = await data.InsertOperationAsync(
            TrashOperationType.Trash, fileA, TrashOperationStatus.Completed, publicId: PublicId(300));
        var operationB = await data.InsertOperationAsync(
            TrashOperationType.Trash, fileB, TrashOperationStatus.Completed, publicId: PublicId(200));
        var operationC = await data.InsertOperationAsync(
            TrashOperationType.Trash, fileC, TrashOperationStatus.Completed, publicId: PublicId(100));
        await data.SetStatesAsync(ContentLifecycleStatus.Trashed, operationA, [fileA], trashedAt: trashedAt);
        await data.SetStatesAsync(ContentLifecycleStatus.Trashed, operationB, [fileB], trashedAt: trashedAt);
        await data.SetStatesAsync(ContentLifecycleStatus.Trashed, operationC, [fileC], trashedAt: trashedAt);
        await using var scope = database.CreateScope();

        var first = RequireSuccess(await scope.TrashList.ReadPageAsync(
            SpaceId, database.MountId, null, 2, ContentEntryTypeFilter.File, sort, descending));
        var expectedFirst = descending
            ? new[] { fileC.PublicId!.Value, fileB.PublicId!.Value }
            : new[] { fileA.PublicId!.Value, fileB.PublicId!.Value };
        Assert.Multiple(() =>
        {
            Assert.That(first.Items.Select(item => item.Target.PublicId), Is.EqualTo(expectedFirst));
            Assert.That(first.NextCursor, Is.Not.Null);
        });

        await using (var sql = await database.OpenConnectionAsync())
        {
            await sql.ExecuteAsync("""
                UPDATE directory_entries
                SET lifecycle_status = 'ACTIVE'::content_lifecycle_status_t, trash_operation_id = NULL,
                    trashed_at = NULL, purged_at = NULL, version = version + 1, updated_at = @UpdatedAt
                WHERE id = @Id
                """, new { fileB.Id, UpdatedAt = FolderRepositoryTestDatabase.UpdatedAt.AddMinutes(5) });
        }

        var second = RequireSuccess(await scope.TrashList.ReadPageAsync(
            SpaceId, database.MountId, first.NextCursor, 2, ContentEntryTypeFilter.File, sort, descending));

        Assert.Multiple(() =>
        {
            Assert.That(second.Items.Select(item => item.Target.PublicId), Is.EqualTo(descending
                ? new[] { fileA.PublicId!.Value }
                : new[] { fileC.PublicId!.Value }));
            Assert.That(second.NextCursor, Is.Null);
        });
    }

    [Test]
    [Explicit("Pending trash repository implementation.")]
    [Category("TrashRepositoryPendingContract")]
    [Property("CaseId", "RP-76-DB-05")]
    public async Task ReadPageAsync_ShouldOrderByNameAndTrashedAtWithoutGapsAcrossGroups()
    {
        var folderA = await SeedRootAsync(
            true, "beta", normalizedName: "BETA",
            trashedAt: FolderRepositoryTestDatabase.CreatedAt.AddHours(-1));
        var fileF = await SeedRootAsync(
            false, "F", normalizedName: "F",
            trashedAt: FolderRepositoryTestDatabase.CreatedAt);
        var folderB = await SeedRootAsync(
            true, "Gamma", normalizedName: "GAMMA",
            trashedAt: FolderRepositoryTestDatabase.CreatedAt.AddHours(-2));
        await using var scope = database.CreateScope();

        var byName = await CollectPagesAsync(scope, ContentEntryTypeFilter.All, TrashListSort.Name, false, 1);
        var byTrashedAsc = await CollectPagesAsync(scope, ContentEntryTypeFilter.All, TrashListSort.TrashedAt, false, 1);
        var byTrashedDesc = await CollectPagesAsync(scope, ContentEntryTypeFilter.All, TrashListSort.TrashedAt, true, 1);

        Assert.Multiple(() =>
        {
            Assert.That(byName.SelectMany(page => page.Items).Select(item => item.Target.PublicId), Is.EqualTo(new[]
            {
                folderA.Entry.PublicId!.Value,
                folderB.Entry.PublicId!.Value,
                fileF.Entry.PublicId!.Value,
            }));
            Assert.That(byTrashedAsc.SelectMany(page => page.Items).Select(item => item.Target.PublicId), Is.EqualTo(new[]
            {
                folderB.Entry.PublicId!.Value,
                folderA.Entry.PublicId!.Value,
                fileF.Entry.PublicId!.Value,
            }));
            Assert.That(byTrashedDesc.SelectMany(page => page.Items).Select(item => item.Target.PublicId), Is.EqualTo(new[]
            {
                folderA.Entry.PublicId!.Value,
                folderB.Entry.PublicId!.Value,
                fileF.Entry.PublicId!.Value,
            }));
            Assert.That(byName, Has.Count.EqualTo(3));
            Assert.That(byTrashedAsc, Has.Count.EqualTo(3));
            Assert.That(byTrashedDesc, Has.Count.EqualTo(3));
            Assert.That(byName[^1].NextCursor, Is.Null);
            Assert.That(byTrashedAsc[^1].NextCursor, Is.Null);
            Assert.That(byTrashedDesc[^1].NextCursor, Is.Null);
        });
    }

    [Test]
    [Explicit("Pending trash repository implementation.")]
    [Category("TrashRepositoryPendingContract")]
    [Property("CaseId", "RP-76-DB-06")]
    public async Task ReadPageAsync_ShouldRejectMismatchedMalformedAndWrongValueCursors()
    {
        await SeedRootAsync(true, "alpha", normalizedName: "ALPHA");
        await SeedRootAsync(true, "beta", normalizedName: "BETA");
        await SeedRootAsync(false, "one.txt", normalizedName: "ONE.TXT", sizeBytes: 1);
        await SeedRootAsync(false, "two.txt", normalizedName: "TWO.TXT", sizeBytes: 2);
        await using var scope = database.CreateScope();

        var folderNamePage = RequireSuccess(await scope.TrashList.ReadPageAsync(
            SpaceId, database.MountId, null, 1, ContentEntryTypeFilter.Folder, TrashListSort.Name, false));
        var fileSizePage = RequireSuccess(await scope.TrashList.ReadPageAsync(
            SpaceId, database.MountId, null, 1, ContentEntryTypeFilter.File, TrashListSort.Size, false));
        Assert.Multiple(() =>
        {
            Assert.That(folderNamePage.NextCursor, Is.Not.Null);
            Assert.That(fileSizePage.NextCursor, Is.Not.Null);
        });

        var folderNameToken = folderNamePage.NextCursor!;
        var stringValueToken = ContentCursorMutator.SetSortValue(
            fileSizePage.NextCursor!, JsonValue.Create("SOMENAME"));
        var calls = new (string Context, string Cursor)[]
        {
            ("folder NAME token for SIZE", folderNameToken),
            ("malformed token", "not-a-cursor"),
            ("file SIZE token with string value", stringValueToken),
        };

        foreach (var (context, cursor) in calls)
        {
            var result = await scope.TrashList.ReadPageAsync(
                SpaceId, database.MountId, cursor, 10, ContentEntryTypeFilter.All, TrashListSort.Size, false);
            TrashRepositoryAssertions.AssertCursorInvalid(result, context);
        }
    }

    private async Task<(SeededEntry Entry, SeededOperation Operation)> SeedRootAsync(
        bool folder,
        string name,
        string? normalizedName = null,
        long sizeBytes = 128,
        DateTimeOffset? trashedAt = null,
        long? mountId = null,
        Guid? publicId = null,
        Guid? operationPublicId = null)
    {
        var mount = mountId ?? database.MountId;
        var created = FolderRepositoryTestDatabase.CreatedAt.AddHours(-6);
        SeededEntry entry = folder
            ? await database.InsertFolderAsync(
                mount, null, name, normalizedName: normalizedName, createdAt: created, publicId: publicId)
            : await database.InsertFileAsync(
                mount, null, name, normalizedName: normalizedName, sizeBytes: sizeBytes,
                createdAt: created, publicId: publicId);
        var operation = await data.InsertOperationAsync(
            TrashOperationType.Trash, entry, TrashOperationStatus.Completed, publicId: operationPublicId);
        await data.SetStatesAsync(
            ContentLifecycleStatus.Trashed, operation, [entry],
            trashedAt: trashedAt ?? FolderRepositoryTestDatabase.TrashedAt);
        return (entry, operation);
    }

    private async Task<IReadOnlyList<TrashListReadPage>> CollectPagesAsync(
        FolderRepositoryScope scope,
        ContentEntryTypeFilter type,
        TrashListSort sort,
        bool descending,
        int limit,
        long? mountId = null)
    {
        var mount = mountId ?? database.MountId;
        var pages = new List<TrashListReadPage>();
        string? cursor = null;
        for (var index = 0; index < 100; index++)
        {
            var page = RequireSuccess(await scope.TrashList.ReadPageAsync(
                SpaceId, mount, cursor, limit, type, sort, descending));
            pages.Add(page);
            Assert.That(page.Items.Count, Is.LessThanOrEqualTo(limit));
            if (page.NextCursor is null)
            {
                return pages;
            }

            cursor = page.NextCursor;
        }

        Assert.Fail("Page traversal exceeded the safety limit.");
        return pages;
    }

    private static Guid PublicId(int ordinal) =>
        Guid.Parse($"00000000-0000-7000-8000-{ordinal:D12}");
}
