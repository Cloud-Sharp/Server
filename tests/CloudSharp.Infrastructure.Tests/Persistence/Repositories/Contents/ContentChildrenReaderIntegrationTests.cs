using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.UseCases.Contents;
using CloudSharp.Core.UseCases.Contents.Listings;
using Dapper;
using FluentResults;
using Npgsql;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Contents;

/// <summary>RP-45 IContentChildrenReader.ReadAsync의 PostgreSQL 계약이다.</summary>
[TestFixture]
[Explicit]
[Category("Integration")]
[Category("ContentRepositoryContract")]
[NonParallelizable]
public sealed class ContentChildrenReaderIntegrationTests
{
    private FolderRepositoryTestDatabase? database;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        ContentRepositoryContractGate.EnsureEnabled();
        database = new FolderRepositoryTestDatabase("cloudsharp_content_children_reader_tests");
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
    public async Task ReadAsync_RP_45_DB_01_ShouldReturnOnlyTheRequestedLocation()
    {
        var mountId = database!.MountId;
        var p = await database.InsertFolderAsync(mountId, null, "P");
        var f = await database.InsertFileAsync(mountId, null, "F");
        var q = await database.InsertFolderAsync(mountId, p.Id, "Q");
        var g = await database.InsertFileAsync(mountId, p.Id, "G");
        await database.InsertFileAsync(mountId, q.Id, "H");
        // 같은 이름 트리를 다른 Mount와 다른 Space에도 둔다.
        var nP = await database.InsertFolderAsync(database.OtherMountId, null, "P");
        await database.InsertFileAsync(database.OtherMountId, null, "F");
        await database.InsertFolderAsync(database.OtherMountId, nP.Id, "Q");
        var foreignP = await database.InsertFolderAsync(database.ForeignMountId, null, "P");
        await database.InsertFileAsync(database.ForeignMountId, null, "F");
        await using var scope = database.CreateScope();

        var root = FolderRepositoryAssertions.RequireSuccess(await ReadAsync(scope, null, null, 50, ContentEntryTypeFilter.All, ContentChildrenSort.UpdatedAt, true));
        var underP = FolderRepositoryAssertions.RequireSuccess(await ReadAsync(scope, p.Id, null, 50, ContentEntryTypeFilter.All, ContentChildrenSort.UpdatedAt, true));
        var nParent = FolderRepositoryAssertions.RequireSuccess(await ReadAsync(scope, nP.Id, null, 50, ContentEntryTypeFilter.All, ContentChildrenSort.UpdatedAt, true));
        var missingParent = FolderRepositoryAssertions.RequireSuccess(await ReadAsync(scope, 999999L, null, 50, ContentEntryTypeFilter.All, ContentChildrenSort.UpdatedAt, true));
        var foreignRoot = FolderRepositoryAssertions.RequireSuccess(await ReadAsync(scope, null, null, 50, ContentEntryTypeFilter.All, ContentChildrenSort.UpdatedAt, true, spaceId: FolderRepositoryTestDatabase.OtherSpaceId));
        var foreignUnderP = FolderRepositoryAssertions.RequireSuccess(await ReadAsync(scope, p.Id, null, 50, ContentEntryTypeFilter.All, ContentChildrenSort.UpdatedAt, true, spaceId: FolderRepositoryTestDatabase.OtherSpaceId));

        Assert.Multiple(() =>
        {
            Assert.That(root.Items.Select(item => item.Id), Is.EquivalentTo(new[] { p.Id, f.Id }));
            Assert.That(root.Items.All(item => item.ParentFolderPublicId is null), Is.True);
            Assert.That(underP.Items.Select(item => item.Id), Is.EquivalentTo(new[] { q.Id, g.Id }));
            Assert.That(underP.Items.Select(item => item.ParentFolderPublicId), Is.All.EqualTo(p.PublicId));
            Assert.That(nParent.Items, Is.Empty);
            Assert.That(nParent.NextCursor, Is.Null);
            Assert.That(missingParent.Items, Is.Empty);
            Assert.That(missingParent.NextCursor, Is.Null);
            Assert.That(foreignRoot.Items, Is.Empty);
            Assert.That(foreignUnderP.Items, Is.Empty);
        });
    }

    [TestCase(ParentFixture.Active)]
    [TestCase(ParentFixture.TrashingSelf)]
    [TestCase(ParentFixture.ParentTrashing)]
    public async Task ReadAsync_RP_45_DB_02_ShouldShowOnlyLiveLifecycleStatuses(ParentFixture parentFixture)
    {
        var mountId = database!.MountId;
        var p = await SeedParentAsync(parentFixture);
        foreach (var status in Enum.GetValues<ContentLifecycleStatus>())
        {
            await database.InsertFolderAsync(mountId, p.Id, $"Folder {status}", status: status);
            await database.InsertFileAsync(mountId, p.Id, $"File {status}", status: status);
        }

        await using var scope = database.CreateScope();
        var allPages = await CollectAsync(scope, p.Id, 3, ContentEntryTypeFilter.All, ContentChildrenSort.UpdatedAt, true);
        var folderPages = await CollectAsync(scope, p.Id, 3, ContentEntryTypeFilter.Folder, ContentChildrenSort.UpdatedAt, true);
        var filePages = await CollectAsync(scope, p.Id, 3, ContentEntryTypeFilter.File, ContentChildrenSort.UpdatedAt, true);

        var visible = new[] { ContentLifecycleStatus.Active, ContentLifecycleStatus.Trashing, ContentLifecycleStatus.Restoring };
        var allItems = allPages.SelectMany(page => page.Items).ToArray();
        Assert.Multiple(() =>
        {
            Assert.That(allPages, Has.Count.EqualTo(2));
            Assert.That(allPages[0].Items, Has.Count.EqualTo(3));
            Assert.That(allPages[0].NextCursor, Is.Not.Null);
            Assert.That(allPages[1].Items, Has.Count.EqualTo(3));
            Assert.That(allPages[1].NextCursor, Is.Null);
            Assert.That(allItems, Has.Length.EqualTo(6));
            Assert.That(allItems.All(item => visible.Contains(item.LifecycleStatus)), Is.True);
            Assert.That(allItems.Select(item => item.Name), Is.EquivalentTo(
                visible.SelectMany(status => new[] { $"Folder {status}", $"File {status}" })));
            Assert.That(folderPages, Has.Count.EqualTo(1));
            Assert.That(folderPages[0].Items, Has.Count.EqualTo(3));
            Assert.That(folderPages[0].NextCursor, Is.Null);
            Assert.That(filePages, Has.Count.EqualTo(1));
            Assert.That(filePages[0].Items, Has.Count.EqualTo(3));
            Assert.That(filePages[0].NextCursor, Is.Null);
        });
    }

    [Test]
    public async Task ReadAsync_RP_45_DB_03_ShouldMapFolderAndFileSnapshotsFromStoredRows()
    {
        var mountId = database!.MountId;
        var p = await database.InsertFolderAsync(mountId, null, "P");
        var created = FolderRepositoryTestDatabase.CreatedAt;
        var docs = await database.InsertFolderAsync(
            mountId, p.Id, "Docs", createdAt: created, updatedAt: created.Microsecond(5));
        var releasedAt = created.AddMinutes(5);
        var photo = await database.InsertFileAsync(
            mountId, p.Id, "Photo.jpg",
            normalizedName: "PHOTO.JPG",
            scanStatus: FileScanStatus.Malicious,
            sizeBytes: 4294967296,
            mimeType: "image/jpeg",
            malwareReleasedAt: releasedAt,
            createdAt: created.Microsecond(1),
            updatedAt: created.Microsecond(6));
        var empty = await database.InsertFileAsync(
            mountId, p.Id, "Empty",
            scanStatus: FileScanStatus.Skipped,
            sizeBytes: 0,
            mimeType: null,
            malwareReleasedAt: null,
            createdAt: created.Microsecond(2),
            updatedAt: created.Microsecond(7));
        await using var scope = database.CreateScope();

        var page = FolderRepositoryAssertions.RequireSuccess(await ReadAsync(scope, p.Id, null, 50, ContentEntryTypeFilter.All, ContentChildrenSort.UpdatedAt, true));
        await using var sql = await database.OpenConnectionAsync();
        var docsRow = await FolderRepositoryAssertions.ReadEntryAsync(sql, docs.Id);
        var photoRow = await FolderRepositoryAssertions.ReadEntryAsync(sql, photo.Id);
        var emptyRow = await FolderRepositoryAssertions.ReadEntryAsync(sql, empty.Id);
        var photoFile = await ContentRepositoryTestData.ReadFileContentRowAsync(sql, photo.Id);
        var emptyFile = await ContentRepositoryTestData.ReadFileContentRowAsync(sql, empty.Id);

        var docsSnapshot = ContentRepositoryTestData.SingleByName(page, "Docs");
        var photoSnapshot = ContentRepositoryTestData.SingleByName(page, "Photo.jpg");
        var emptySnapshot = ContentRepositoryTestData.SingleByName(page, "Empty");

        Assert.Multiple(() =>
        {
            Assert.That(docsSnapshot, Is.TypeOf<FolderEntryReadSnapshot>());
            Assert.That(photoSnapshot, Is.TypeOf<FileEntryReadSnapshot>());
            Assert.That(emptySnapshot, Is.TypeOf<FileEntryReadSnapshot>());
        });
        ContentRepositoryTestData.AssertSnapshotMatchesEntryRow(docsSnapshot, docsRow, p.PublicId);
        ContentRepositoryTestData.AssertSnapshotMatchesEntryRow(photoSnapshot, photoRow, p.PublicId);
        ContentRepositoryTestData.AssertSnapshotMatchesEntryRow(emptySnapshot, emptyRow, p.PublicId);
        ContentRepositoryTestData.AssertFileSnapshotMatchesFileRow((FileEntryReadSnapshot)photoSnapshot, photoFile);
        ContentRepositoryTestData.AssertFileSnapshotMatchesFileRow((FileEntryReadSnapshot)emptySnapshot, emptyFile);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ReadAsync_RP_45_DB_04_ShouldOrderEverySortAndDirectionWithoutGapsOrDuplicates(bool underFolder)
    {
        var mountId = database!.MountId;
        long? parentId = null;
        if (underFolder)
        {
            parentId = (await database.InsertFolderAsync(mountId, null, "P")).Id;
        }

        var scenario = await ContentRepositoryTestData.SeedSixEntriesAsync(database, mountId, parentId);
        await using var scope = database.CreateScope();

        foreach (var sort in Enum.GetValues<ContentChildrenSort>())
        {
            foreach (var descending in new[] { false, true })
            {
                var expectedAll = ContentRepositoryTestData.ExpectedSixEntryOrder(
                    scenario, sort, descending, ContentEntryTypeFilter.All).Select(entry => entry.Id).ToArray();
                foreach (var limit in new[] { 1, 2, 3 })
                {
                    var pages = await CollectAsync(scope, parentId, limit, ContentEntryTypeFilter.All, sort, descending);
                    Assert.That(
                        ContentRepositoryAssertions.Ids(pages),
                        Is.EqualTo(expectedAll),
                        $"sort={sort} descending={descending} limit={limit}");
                    AssertPageSizes(pages, limit);
                    ContentRepositoryAssertions.AssertNoDuplicateIds(pages);
                }

                foreach (var type in new[] { ContentEntryTypeFilter.Folder, ContentEntryTypeFilter.File })
                {
                    var expected = ContentRepositoryTestData.ExpectedSixEntryOrder(scenario, sort, descending, type)
                        .Select(entry => entry.Id).ToArray();
                    var pages = await CollectAsync(scope, parentId, 1, type, sort, descending);
                    Assert.That(
                        ContentRepositoryAssertions.Ids(pages),
                        Is.EqualTo(expected),
                        $"sort={sort} descending={descending} type={type}");
                    AssertPageSizes(pages, 1);
                }
            }
        }
    }

    [TestCase(1, 0)]
    [TestCase(1, 1)]
    [TestCase(1, 2)]
    [TestCase(100, 0)]
    [TestCase(100, 100)]
    [TestCase(100, 101)]
    public async Task ReadAsync_RP_45_DB_05_ShouldPageFileTypeAtExactLimitBoundaries(int limit, int fileCount)
    {
        var mountId = database!.MountId;
        var p = await database.InsertFolderAsync(mountId, null, "P");
        var seeded = new List<SeededEntry>(fileCount);
        for (var index = 0; index < fileCount; index++)
        {
            seeded.Add(await database.InsertFileAsync(
                mountId, p.Id, $"File {index:D4}", createdAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(index)));
        }

        await database.InsertFileAsync(mountId, p.Id, "Trashed file", status: ContentLifecycleStatus.Trashed);
        await database.InsertFolderAsync(mountId, p.Id, "Folder");
        await using var scope = database.CreateScope();

        var first = FolderRepositoryAssertions.RequireSuccess(
            await ReadAsync(scope, p.Id, null, limit, ContentEntryTypeFilter.File, ContentChildrenSort.UpdatedAt, true));

        if (fileCount == 0)
        {
            ContentRepositoryAssertions.AssertEmpty(first);
            return;
        }

        if (fileCount == limit)
        {
            Assert.Multiple(() =>
            {
                Assert.That(first.Items, Has.Count.EqualTo(limit));
                Assert.That(first.Items.Select(item => item.Id), Is.EquivalentTo(seeded.Select(entry => entry.Id)));
                Assert.That(first.NextCursor, Is.Null);
            });
            return;
        }

        var second = FolderRepositoryAssertions.RequireSuccess(
            await ReadAsync(scope, p.Id, first.NextCursor, limit, ContentEntryTypeFilter.File, ContentChildrenSort.UpdatedAt, true));
        var all = first.Items.Concat(second.Items).ToArray();
        Assert.Multiple(() =>
        {
            Assert.That(first.Items, Has.Count.EqualTo(limit));
            Assert.That(first.NextCursor, Is.Not.Null);
            Assert.That(second.Items, Has.Count.EqualTo(1));
            Assert.That(second.NextCursor, Is.Null);
            Assert.That(all.Select(item => item.Id), Is.EquivalentTo(seeded.Select(entry => entry.Id)));
        });
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task ReadAsync_RP_45_DB_06_ShouldContinueAfterTheNamedPositionAcrossConcurrentChanges(bool deleteBasis)
    {
        var mountId = database!.MountId;
        await database.InsertFileAsync(mountId, null, "Able", updatedAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(1));
        var bird = await database.InsertFileAsync(mountId, null, "Bird", updatedAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(2));
        var dove = await database.InsertFileAsync(mountId, null, "Dove", updatedAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(3));
        await database.InsertFileAsync(mountId, null, "Wolf", updatedAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(4));
        await using var scope = database.CreateScope();

        var first = FolderRepositoryAssertions.RequireSuccess(
            await ReadAsync(scope, null, null, 2, ContentEntryTypeFilter.File, ContentChildrenSort.Name, false));
        Assert.Multiple(() =>
        {
            Assert.That(first.Items.Select(item => item.Name), Is.EqualTo(new[] { "Able", "Bird" }));
            Assert.That(first.NextCursor, Is.Not.Null);
        });

        var changedAt = FolderRepositoryTestDatabase.CreatedAt.AddHours(1);
        await using (var competitor = await database.OpenConnectionAsync())
        await using (var transaction = await competitor.BeginTransactionAsync())
        {
            if (deleteBasis)
            {
                await competitor.ExecuteAsync(
                    "DELETE FROM directory_entries WHERE id = @Id", new { Id = bird.Id }, transaction);
            }
            else
            {
                await competitor.ExecuteAsync("""
                    UPDATE directory_entries SET name = 'Zebra', normalized_name = 'ZEBRA' WHERE id = @Id
                    """, new { Id = bird.Id }, transaction);
            }

            await competitor.ExecuteAsync("""
                UPDATE directory_entries SET name = 'Ant', normalized_name = 'ANT' WHERE id = @DoveId;

                WITH new_entries AS (
                    INSERT INTO directory_entries
                        (public_id, space_id, mount_id, parent_folder_id, entry_type, name, normalized_name,
                         lifecycle_status, created_by_user_id, version, created_at, updated_at)
                    SELECT gen_random_uuid(), (SELECT space_id FROM mounts WHERE id = @MountId), @MountId, NULL,
                           'FILE', value, UPPER(value), 'ACTIVE', @UserId, 1, @ChangedAt, @ChangedAt
                    FROM (VALUES ('Bee'), ('Cat')) AS v(value)
                    RETURNING id, mount_id
                )
                INSERT INTO files (id, mount_id, storage_provider, storage_object_key, size_bytes, mime_type, scan_status)
                SELECT id, mount_id, 'local', 'files/' || id::text, 1, 'application/octet-stream', 'PENDING'
                FROM new_entries;
                """, new
            {
                MountId = mountId,
                DoveId = dove.Id,
                UserId = FolderRepositoryTestDatabase.UserId,
                ChangedAt = changedAt,
            }, transaction);
            await transaction.CommitAsync();
        }

        var second = FolderRepositoryAssertions.RequireSuccess(
            await ReadAsync(scope, null, first.NextCursor, 3, ContentEntryTypeFilter.File, ContentChildrenSort.Name, false));

        var expected = deleteBasis
            ? new[] { "Cat", "Wolf" }
            : new[] { "Cat", "Wolf", "Zebra" };
        Assert.Multiple(() =>
        {
            Assert.That(second.Items.Select(item => item.Name), Is.EqualTo(expected));
            Assert.That(second.NextCursor, Is.Null);
            Assert.That(second.Items.Select(item => item.Name), Has.No.Member("Ant"));
            Assert.That(second.Items.Select(item => item.Name), Has.No.Member("Bee"));
        });
    }

    [Test]
    public async Task ReadAsync_RP_45_DB_07_WithMalformedOrMismatchedCursors_ShouldReturnCursorInvalid()
    {
        var mountId = database!.MountId;
        var p = await database.InsertFolderAsync(mountId, null, "P");
        await database.InsertFolderAsync(mountId, p.Id, "Folder A", createdAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(1));
        await database.InsertFolderAsync(mountId, p.Id, "Folder B", createdAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(2));
        await database.InsertFileAsync(mountId, p.Id, "File A", sizeBytes: 10, createdAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(3));
        await database.InsertFileAsync(mountId, p.Id, "File B", sizeBytes: 20, createdAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(4));
        await using var scope = database.CreateScope();

        var folderTokens = new Dictionary<ContentChildrenSort, string>();
        var fileTokens = new Dictionary<ContentChildrenSort, string>();
        foreach (var sort in Enum.GetValues<ContentChildrenSort>())
        {
            var folderPage = FolderRepositoryAssertions.RequireSuccess(
                await ReadAsync(scope, p.Id, null, 1, ContentEntryTypeFilter.All, sort, false));
            folderTokens[sort] = folderPage.NextCursor!;
            var filePage = FolderRepositoryAssertions.RequireSuccess(
                await ReadAsync(scope, p.Id, null, 1, ContentEntryTypeFilter.File, sort, false));
            fileTokens[sort] = filePage.NextCursor!;
            Assert.Multiple(() =>
            {
                Assert.That(folderTokens[sort], Is.Not.Null);
                Assert.That(fileTokens[sort], Is.Not.Null);
            });
        }

        var folderName = folderTokens[ContentChildrenSort.Name];
        var folderSize = folderTokens[ContentChildrenSort.Size];
        var fileName = fileTokens[ContentChildrenSort.Name];
        var fileSize = fileTokens[ContentChildrenSort.Size];
        var fileUpdated = fileTokens[ContentChildrenSort.UpdatedAt];

        var calls = new (string Context, string Cursor, ContentChildrenSort Sort)[]
        {
            ("unparseable", "not-a-cursor", ContentChildrenSort.Name),
            ("unsupported version", ContentCursorMutator.SetVersion(folderName, 999), ContentChildrenSort.Name),
            ("unknown sort kind", ContentCursorMutator.SetSortKind(folderName, "BOGUS"), ContentChildrenSort.Name),
            ("unknown group", ContentCursorMutator.SetGroup(folderName, System.Text.Json.Nodes.JsonValue.Create("BOGUS")), ContentChildrenSort.Name),
            ("missing sort kind", ContentCursorMutator.Remove(folderName, CursorField.SortKind), ContentChildrenSort.Name),
            ("missing group", ContentCursorMutator.Remove(folderName, CursorField.Group), ContentChildrenSort.Name),
            ("missing sort value", ContentCursorMutator.Remove(folderName, CursorField.SortValue), ContentChildrenSort.Name),
            ("missing public id", ContentCursorMutator.Remove(folderName, CursorField.PublicId), ContentChildrenSort.Name),
            ("file size token for name", fileSize, ContentChildrenSort.Name),
            ("name token for updated-at", fileName, ContentChildrenSort.UpdatedAt),
            ("updated-at token for size", fileUpdated, ContentChildrenSort.Size),
            ("folder name token for size", ContentCursorMutator.SetSortKind(folderName, "SIZE"), ContentChildrenSort.Size),
            ("folder size token for name", ContentCursorMutator.SetSortKind(folderSize, "NAME"), ContentChildrenSort.Name),
            ("size token folder group with bytes", ContentCursorMutator.SetSortValueAndGroup(
                folderSize, System.Text.Json.Nodes.JsonValue.Create(42L), System.Text.Json.Nodes.JsonValue.Create("FOLDER")), ContentChildrenSort.Size),
            ("size token file group with name", ContentCursorMutator.SetSortValueAndGroup(
                fileSize, System.Text.Json.Nodes.JsonValue.Create("SOMENAME"), System.Text.Json.Nodes.JsonValue.Create("FILE")), ContentChildrenSort.Size),
        };

        foreach (var (context, cursor, sort) in calls)
        {
            var result = await ReadAsync(scope, p.Id, cursor, 1, ContentEntryTypeFilter.All, sort, false);
            ContentRepositoryAssertions.AssertCursorInvalid(result, context);
        }
    }

    [Test]
    public async Task ReadAsync_RP_45_DB_08_ShouldReadTheCommittedSnapshotWithoutTracking()
    {
        var mountId = database!.MountId;
        var p = await database.InsertFolderAsync(mountId, null, "P");
        var oldUpdatedAt = FolderRepositoryTestDatabase.CreatedAt.AddMinutes(1);
        var old = await database.InsertFileAsync(mountId, p.Id, "Old", updatedAt: oldUpdatedAt);
        var renamedAt = FolderRepositoryTestDatabase.CreatedAt.AddHours(1);
        await using var holder = await database.OpenConnectionAsync();
        await using var holderTransaction = await holder.BeginTransactionAsync();
        await holder.ExecuteAsync("""
            UPDATE directory_entries
            SET name = 'New', normalized_name = 'NEW', updated_at = @RenamedAt
            WHERE id = @Id
            """, new { Id = old.Id, RenamedAt = renamedAt }, holderTransaction);
        await using var scope = database.CreateScope();

        var first = FolderRepositoryAssertions.RequireSuccess(
            await ReadAsync(scope, p.Id, null, 50, ContentEntryTypeFilter.All, ContentChildrenSort.UpdatedAt, true)
                .WaitAsync(FolderRepositoryTestDatabase.Timeout));
        Assert.Multiple(() =>
        {
            Assert.That(first.Items, Has.Count.EqualTo(1));
            Assert.That(first.Items[0].Name, Is.EqualTo("Old"));
            Assert.That(first.Items[0].UpdatedAt, Is.EqualTo(oldUpdatedAt));
            Assert.That(scope.Context.ChangeTracker.Entries(), Is.Empty);
        });

        await holderTransaction.CommitAsync();

        var second = FolderRepositoryAssertions.RequireSuccess(
            await ReadAsync(scope, p.Id, null, 50, ContentEntryTypeFilter.All, ContentChildrenSort.UpdatedAt, true));
        Assert.Multiple(() =>
        {
            Assert.That(second.Items, Has.Count.EqualTo(1));
            Assert.That(second.Items[0].Name, Is.EqualTo("New"));
            Assert.That(second.Items[0].UpdatedAt, Is.EqualTo(renamedAt));
            Assert.That(first.Items[0].Name, Is.EqualTo("Old"));
            Assert.That(scope.Context.ChangeTracker.Entries(), Is.Empty);
        });
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task ReadAsync_RP_45_DB_09_WhileTableIsExclusivelyLocked_ShouldCancelOrReturnDependencyUnavailable(bool cancel)
    {
        var mountId = database!.MountId;
        await database.InsertFileAsync(mountId, null, "Locked file");
        await using var tableLock = await ContentRepositoryLocking.HoldTableLockAsync(database);
        await using var scope = database.CreateScope();
        using var cancellation = new CancellationTokenSource();
        var reader = await ContentRepositoryLocking.StartReaderAsync(
            scope,
            ct => ReadAsync(scope, null, null, 50, ContentEntryTypeFilter.All, ContentChildrenSort.UpdatedAt, true, cancellationToken: ct),
            cancellation.Token);
        await using var observer = await database.OpenConnectionAsync();

        await ContentRepositoryLocking.WaitUntilBlockedByAsync(observer, reader, tableLock.BackendPid);

        if (cancel)
        {
            await cancellation.CancelAsync();
            Assert.ThrowsAsync<OperationCanceledException>(async () => await reader.Call);
        }
        else
        {
            await ContentRepositoryLocking.TerminateSessionAsync(observer, reader.BackendPid);
            var result = await reader.Call;
            FolderRepositoryAssertions.AssertErrorCode(result, ErrorCodes.Common.DependencyUnavailable);
        }
    }

    [Test]
    public async Task ReadAsync_RP_45_DB_10_WithUnknownScanStatusLabel_ShouldPropagateConversionFailure()
    {
        await using var unknown = await ContentUnknownScanDatabase.CreateAsync(database!);
        await using (var sql = await unknown.OpenConnectionAsync())
        {
            await sql.ExecuteAsync("""
                WITH entry AS (
                    INSERT INTO directory_entries
                        (public_id, space_id, mount_id, parent_folder_id, entry_type, name, normalized_name,
                         lifecycle_status, created_by_user_id, version, created_at, updated_at)
                    VALUES (gen_random_uuid(), @SpaceId, @MountId, NULL, 'FILE', 'Odd', 'ODD', 'ACTIVE', 1, 1, @Now, @Now)
                    RETURNING id
                )
                INSERT INTO files (id, mount_id, storage_provider, storage_object_key, size_bytes, mime_type, scan_status)
                SELECT id, @MountId, 'local', 'files/unknown', 1, 'application/octet-stream',
                       'UNMAPPED_SCAN'::file_scan_status_t
                FROM entry;
                """, new
            {
                SpaceId = unknown.SpaceId,
                MountId = unknown.MountId,
                Now = FolderRepositoryTestDatabase.CreatedAt,
            });
        }

        await using var scope = unknown.CreateScope();
        var exception = Assert.ThrowsAsync<InvalidOperationException>(
            async () => await scope.Children.ReadAsync(
                unknown.SpaceId, unknown.MountId, null, null, 50,
                ContentEntryTypeFilter.All, ContentChildrenSort.UpdatedAt, true));
        Assert.That(exception, Is.Not.InstanceOf<NotImplementedException>());
    }

    [Test]
    public async Task ReadAsync_RP_45_DB_11_WithCursorFromTheOtherGroup_ShouldResolveItAsPosition()
    {
        var mountId = database!.MountId;
        var p = await database.InsertFolderAsync(mountId, null, "P");
        var d1 = await database.InsertFolderAsync(mountId, p.Id, "D1", updatedAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(1));
        var d2 = await database.InsertFolderAsync(mountId, p.Id, "D2", updatedAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(2));
        var f1 = await database.InsertFileAsync(mountId, p.Id, "F1", updatedAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(3));
        var f2 = await database.InsertFileAsync(mountId, p.Id, "F2", updatedAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(4));
        await using var scope = database.CreateScope();

        foreach (var descending in new[] { false, true })
        {
            var folderPage = FolderRepositoryAssertions.RequireSuccess(
                await ReadAsync(scope, p.Id, null, 1, ContentEntryTypeFilter.All, ContentChildrenSort.Name, descending));
            var filePage = FolderRepositoryAssertions.RequireSuccess(
                await ReadAsync(scope, p.Id, null, 1, ContentEntryTypeFilter.File, ContentChildrenSort.Name, descending));
            Assert.Multiple(() =>
            {
                Assert.That(folderPage.NextCursor, Is.Not.Null);
                Assert.That(filePage.NextCursor, Is.Not.Null);
            });

            var fileFromFolderCursor = await ReadAsync(
                scope, p.Id, folderPage.NextCursor, 50, ContentEntryTypeFilter.File, ContentChildrenSort.Name, descending);
            var folderFromFileCursor = await ReadAsync(
                scope, p.Id, filePage.NextCursor, 50, ContentEntryTypeFilter.Folder, ContentChildrenSort.Name, descending);
            Assert.That(fileFromFolderCursor.IsSuccess, Is.True, fileFromFolderCursor.ToString());
            Assert.That(folderFromFileCursor.IsSuccess, Is.True, folderFromFileCursor.ToString());

            var expectedFiles = descending ? new[] { f2.Id, f1.Id } : new[] { f1.Id, f2.Id };
            Assert.Multiple(() =>
            {
                Assert.That(fileFromFolderCursor.Value.Items.Select(item => item.Id), Is.EqualTo(expectedFiles));
                Assert.That(fileFromFolderCursor.Value.NextCursor, Is.Null);
                Assert.That(folderFromFileCursor.Value.Items, Is.Empty);
                Assert.That(folderFromFileCursor.Value.NextCursor, Is.Null);
            });
        }
    }

    private async Task<SeededEntry> SeedParentAsync(ParentFixture fixture)
    {
        var mountId = database!.MountId;
        return fixture switch
        {
            ParentFixture.Active => await database.InsertFolderAsync(mountId, null, "P"),
            ParentFixture.TrashingSelf => await database.InsertFolderAsync(
                mountId, null, "P", status: ContentLifecycleStatus.Trashing),
            _ => await SeedParentTrashingTreeAsync(mountId),
        };
    }

    private async Task<SeededEntry> SeedParentTrashingTreeAsync(long mountId)
    {
        var ancestor = await database!.InsertFolderAsync(
            mountId, null, "Ancestor", status: ContentLifecycleStatus.Trashing);
        return await database.InsertFolderAsync(mountId, ancestor.Id, "P");
    }

    private Task<Result<ContentEntryReadPage>> ReadAsync(
        FolderRepositoryScope scope,
        long? parentFolderId,
        string? cursor,
        int limit,
        ContentEntryTypeFilter type,
        ContentChildrenSort sort,
        bool descending,
        long? mountId = null,
        long? spaceId = null,
        CancellationToken cancellationToken = default) =>
        scope.Children.ReadAsync(
            spaceId ?? FolderRepositoryTestDatabase.SpaceId,
            mountId ?? database!.MountId,
            parentFolderId,
            cursor,
            limit,
            type,
            sort,
            descending,
            cancellationToken);

    private Task<IReadOnlyList<ContentEntryReadPage>> CollectAsync(
        FolderRepositoryScope scope,
        long? parentFolderId,
        int limit,
        ContentEntryTypeFilter type,
        ContentChildrenSort sort,
        bool descending) =>
        ContentRepositoryAssertions.CollectPagesAsync(
            cursor => ReadAsync(scope, parentFolderId, cursor, limit, type, sort, descending));

    private static void AssertPageSizes(IReadOnlyList<ContentEntryReadPage> pages, int limit)
    {
        for (var index = 0; index < pages.Count; index++)
        {
            var isLast = index == pages.Count - 1;
            if (isLast)
            {
                Assert.That(pages[index].Items.Count, Is.InRange(1, limit), $"page {index} size");
            }
            else
            {
                Assert.That(pages[index].Items.Count, Is.EqualTo(limit), $"page {index} size");
            }

            Assert.That(pages[index].NextCursor is null, Is.EqualTo(isLast), $"page {index} cursor");
        }
    }

    public enum ParentFixture
    {
        Active,
        TrashingSelf,
        ParentTrashing,
    }
}
