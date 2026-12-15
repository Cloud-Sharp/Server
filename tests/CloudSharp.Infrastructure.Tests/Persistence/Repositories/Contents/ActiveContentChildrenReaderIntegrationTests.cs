using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.UseCases.Contents;
using CloudSharp.Core.UseCases.Contents.Listings;
using Dapper;
using FluentResults;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Contents;

/// <summary>RP-46 IActiveContentChildrenReader.ReadActiveAsync의 PostgreSQL 계약이다.</summary>
[TestFixture]
[Explicit]
[Category("Integration")]
[Category("ContentRepositoryContract")]
[NonParallelizable]
public sealed class ActiveContentChildrenReaderIntegrationTests
{
    private FolderRepositoryTestDatabase? database;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        ContentRepositoryContractGate.EnsureEnabled();
        database = new FolderRepositoryTestDatabase("cloudsharp_active_content_children_reader_tests");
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
    public async Task ReadActiveAsync_RP_46_DB_01_ShouldReturnOnlyTheRequestedSharedLocation()
    {
        var mountId = database!.MountId;
        var r = await database.InsertFolderAsync(mountId, null, "R");
        await database.InsertFileAsync(mountId, null, "F");
        var p = await database.InsertFolderAsync(mountId, r.Id, "P");
        var g = await database.InsertFileAsync(mountId, r.Id, "G");
        var q = await database.InsertFolderAsync(mountId, p.Id, "Q");
        var h = await database.InsertFileAsync(mountId, p.Id, "H");
        var nR = await database.InsertFolderAsync(database.OtherMountId, null, "R");
        await database.InsertFileAsync(database.OtherMountId, null, "F");
        await database.InsertFolderAsync(database.OtherMountId, nR.Id, "P");
        var foreignR = await database.InsertFolderAsync(database.ForeignMountId, null, "R");
        await database.InsertFileAsync(database.ForeignMountId, null, "F");
        await using var scope = database.CreateScope();

        var underR = FolderRepositoryAssertions.RequireSuccess(await ReadAsync(scope, r.Id, null, 50, ContentEntryTypeFilter.All, ContentChildrenSort.UpdatedAt, true));
        var underP = FolderRepositoryAssertions.RequireSuccess(await ReadAsync(scope, p.Id, null, 50, ContentEntryTypeFilter.All, ContentChildrenSort.UpdatedAt, true));
        var foreignParent = FolderRepositoryAssertions.RequireSuccess(await ReadAsync(scope, nR.Id, null, 50, ContentEntryTypeFilter.All, ContentChildrenSort.UpdatedAt, true));
        var missingParent = FolderRepositoryAssertions.RequireSuccess(await ReadAsync(scope, 999999L, null, 50, ContentEntryTypeFilter.All, ContentChildrenSort.UpdatedAt, true));
        var foreignSpace = FolderRepositoryAssertions.RequireSuccess(await ReadAsync(scope, r.Id, null, 50, ContentEntryTypeFilter.All, ContentChildrenSort.UpdatedAt, true, spaceId: FolderRepositoryTestDatabase.OtherSpaceId));

        Assert.Multiple(() =>
        {
            Assert.That(underR.Items.Select(item => item.Id), Is.EquivalentTo(new[] { p.Id, g.Id }));
            Assert.That(underR.Items.Select(item => item.ParentFolderPublicId), Is.All.EqualTo(r.PublicId));
            Assert.That(underP.Items.Select(item => item.Id), Is.EquivalentTo(new[] { q.Id, h.Id }));
            Assert.That(underP.Items.Select(item => item.ParentFolderPublicId), Is.All.EqualTo(p.PublicId));
            Assert.That(foreignParent.Items, Is.Empty);
            Assert.That(missingParent.Items, Is.Empty);
            Assert.That(foreignSpace.Items, Is.Empty);
        });
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task ReadActiveAsync_RP_46_DB_02_ShouldFilterActiveBeforeSlicingPages(bool hasActiveEntries)
    {
        var mountId = database!.MountId;
        var r = await database.InsertFolderAsync(mountId, null, "R");
        await database.InsertFolderAsync(mountId, r.Id, "D1", status: ContentLifecycleStatus.Trashing);
        var d2 = await database.InsertFolderAsync(mountId, r.Id, "D2", status: hasActiveEntries ? ContentLifecycleStatus.Active : ContentLifecycleStatus.Trashed);
        await database.InsertFolderAsync(mountId, r.Id, "D3", status: ContentLifecycleStatus.Restoring);
        await database.InsertFileAsync(mountId, r.Id, "F1", status: ContentLifecycleStatus.Trashing);
        var f2 = await database.InsertFileAsync(mountId, r.Id, "F2", status: hasActiveEntries ? ContentLifecycleStatus.Active : ContentLifecycleStatus.Trashed);
        var f3 = await database.InsertFileAsync(mountId, r.Id, "F3", status: hasActiveEntries ? ContentLifecycleStatus.Active : ContentLifecycleStatus.Purging);
        var f4 = await database.InsertFileAsync(mountId, r.Id, "F4", status: hasActiveEntries ? ContentLifecycleStatus.Active : ContentLifecycleStatus.Purged);
        await database.InsertFileAsync(mountId, r.Id, "F5", status: ContentLifecycleStatus.Restoring);
        await using var scope = database.CreateScope();

        if (!hasActiveEntries)
        {
            var empty = FolderRepositoryAssertions.RequireSuccess(
                await ReadAsync(scope, r.Id, null, 2, ContentEntryTypeFilter.All, ContentChildrenSort.Name, false));
            ContentRepositoryAssertions.AssertEmpty(empty);
            return;
        }

        var first = FolderRepositoryAssertions.RequireSuccess(
            await ReadAsync(scope, r.Id, null, 2, ContentEntryTypeFilter.All, ContentChildrenSort.Name, false));
        var second = FolderRepositoryAssertions.RequireSuccess(
            await ReadAsync(scope, r.Id, first.NextCursor, 2, ContentEntryTypeFilter.All, ContentChildrenSort.Name, false));

        Assert.Multiple(() =>
        {
            Assert.That(first.Items.Select(item => item.Id), Is.EqualTo(new[] { d2.Id, f2.Id }));
            Assert.That(first.NextCursor, Is.Not.Null);
            Assert.That(second.Items.Select(item => item.Id), Is.EqualTo(new[] { f3.Id, f4.Id }));
            Assert.That(second.NextCursor, Is.Null);
        });
    }

    [TestCase(SharedFolderState.AllActive)]
    [TestCase(SharedFolderState.FolderTrashing)]
    [TestCase(SharedFolderState.AncestorTrashing)]
    public async Task ReadActiveAsync_RP_46_DB_03_ShouldMapSnapshotsRegardlessOfAncestorState(SharedFolderState state)
    {
        var mountId = database!.MountId;
        var created = FolderRepositoryTestDatabase.CreatedAt;
        SeededEntry p;
        if (state == SharedFolderState.AncestorTrashing)
        {
            var ancestor = await database.InsertFolderAsync(
                mountId, null, "Ancestor", status: ContentLifecycleStatus.Trashing);
            p = await database.InsertFolderAsync(mountId, ancestor.Id, "P");
        }
        else
        {
            p = await database.InsertFolderAsync(
                mountId, null, "P", status: state == SharedFolderState.FolderTrashing
                    ? ContentLifecycleStatus.Trashing
                    : ContentLifecycleStatus.Active);
        }

        var docs = await database.InsertFolderAsync(mountId, p.Id, "Docs", createdAt: created, updatedAt: created.Microsecond(5));
        var releasedAt = created.AddMinutes(5);
        var photo = await database.InsertFileAsync(
            mountId, p.Id, "Photo.jpg", normalizedName: "PHOTO.JPG",
            scanStatus: FileScanStatus.Malicious, sizeBytes: 4294967296, mimeType: "image/jpeg",
            malwareReleasedAt: releasedAt, createdAt: created.Microsecond(1), updatedAt: created.Microsecond(6));
        var empty = await database.InsertFileAsync(
            mountId, p.Id, "Empty", scanStatus: FileScanStatus.Skipped, sizeBytes: 0, mimeType: null,
            malwareReleasedAt: null, createdAt: created.Microsecond(2), updatedAt: created.Microsecond(7));
        var blocked = await database.InsertFileAsync(
            mountId, p.Id, "Blocked", scanStatus: FileScanStatus.Malicious, sizeBytes: 42,
            mimeType: "application/zip", malwareReleasedAt: null,
            createdAt: created.Microsecond(3), updatedAt: created.Microsecond(8));
        await using var scope = database.CreateScope();

        var page = FolderRepositoryAssertions.RequireSuccess(
            await ReadAsync(scope, p.Id, null, 50, ContentEntryTypeFilter.All, ContentChildrenSort.UpdatedAt, true));
        await using var sql = await database.OpenConnectionAsync();
        var docsRow = await FolderRepositoryAssertions.ReadEntryAsync(sql, docs.Id);
        var photoRow = await FolderRepositoryAssertions.ReadEntryAsync(sql, photo.Id);
        var emptyRow = await FolderRepositoryAssertions.ReadEntryAsync(sql, empty.Id);
        var blockedRow = await FolderRepositoryAssertions.ReadEntryAsync(sql, blocked.Id);

        var docsSnapshot = ContentRepositoryTestData.SingleByName(page, "Docs");
        var photoSnapshot = ContentRepositoryTestData.SingleByName(page, "Photo.jpg");
        var emptySnapshot = ContentRepositoryTestData.SingleByName(page, "Empty");
        var blockedSnapshot = ContentRepositoryTestData.SingleByName(page, "Blocked");

        Assert.Multiple(() =>
        {
            Assert.That(docsSnapshot, Is.TypeOf<FolderEntryReadSnapshot>());
            Assert.That(photoSnapshot, Is.TypeOf<FileEntryReadSnapshot>());
            Assert.That(emptySnapshot, Is.TypeOf<FileEntryReadSnapshot>());
            Assert.That(blockedSnapshot, Is.TypeOf<FileEntryReadSnapshot>());
        });
        ContentRepositoryTestData.AssertSnapshotMatchesEntryRow(docsSnapshot, docsRow, p.PublicId);
        ContentRepositoryTestData.AssertSnapshotMatchesEntryRow(photoSnapshot, photoRow, p.PublicId);
        ContentRepositoryTestData.AssertSnapshotMatchesEntryRow(emptySnapshot, emptyRow, p.PublicId);
        ContentRepositoryTestData.AssertSnapshotMatchesEntryRow(blockedSnapshot, blockedRow, p.PublicId);
        ContentRepositoryTestData.AssertFileSnapshotMatchesFileRow(
            (FileEntryReadSnapshot)photoSnapshot, await ContentRepositoryTestData.ReadFileContentRowAsync(sql, photo.Id));
        ContentRepositoryTestData.AssertFileSnapshotMatchesFileRow(
            (FileEntryReadSnapshot)emptySnapshot, await ContentRepositoryTestData.ReadFileContentRowAsync(sql, empty.Id));
        ContentRepositoryTestData.AssertFileSnapshotMatchesFileRow(
            (FileEntryReadSnapshot)blockedSnapshot, await ContentRepositoryTestData.ReadFileContentRowAsync(sql, blocked.Id));

        var blockedFile = (FileEntryReadSnapshot)blockedSnapshot;
        Assert.Multiple(() =>
        {
            Assert.That(blockedFile.ScanStatus, Is.EqualTo(FileScanStatus.Malicious));
            Assert.That(blockedFile.MalwareReleasedAt, Is.Null);
        });
    }

    [Test]
    public async Task ReadActiveAsync_RP_46_DB_04_ShouldKeepTheSharedSortAndSnapshotContract()
    {
        var mountId = database!.MountId;
        var r = await database.InsertFolderAsync(mountId, null, "R");
        var scenario = await ContentRepositoryTestData.SeedSixEntriesAsync(database, mountId, r.Id);
        await using var scope = database.CreateScope();

        foreach (var sort in Enum.GetValues<ContentChildrenSort>())
        {
            foreach (var descending in new[] { false, true })
            {
                var expectedAll = ContentRepositoryTestData.ExpectedSixEntryOrder(
                    scenario, sort, descending, ContentEntryTypeFilter.All).Select(entry => entry.Id).ToArray();
                foreach (var limit in new[] { 1, 2, 3 })
                {
                    var pages = await CollectAsync(scope, r.Id, limit, ContentEntryTypeFilter.All, sort, descending);
                    Assert.That(ContentRepositoryAssertions.Ids(pages), Is.EqualTo(expectedAll),
                        $"sort={sort} descending={descending} limit={limit}");
                    ContentRepositoryAssertions.AssertNoDuplicateIds(pages);
                    Assert.That(pages[^1].NextCursor, Is.Null);
                }

                foreach (var type in new[] { ContentEntryTypeFilter.Folder, ContentEntryTypeFilter.File })
                {
                    var expected = ContentRepositoryTestData.ExpectedSixEntryOrder(scenario, sort, descending, type)
                        .Select(entry => entry.Id).ToArray();
                    var pages = await CollectAsync(scope, r.Id, 1, type, sort, descending);
                    Assert.That(ContentRepositoryAssertions.Ids(pages), Is.EqualTo(expected),
                        $"sort={sort} descending={descending} type={type}");
                }
            }
        }
    }

    [Test]
    public async Task ReadActiveAsync_RP_46_DB_05_ShouldContinuePastAHiddenBasisEntry()
    {
        var mountId = database!.MountId;
        var r = await database.InsertFolderAsync(mountId, null, "R");
        await database.InsertFileAsync(mountId, r.Id, "Able", updatedAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(1));
        var bird = await database.InsertFileAsync(mountId, r.Id, "Bird", updatedAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(2));
        var dove = await database.InsertFileAsync(mountId, r.Id, "Dove", updatedAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(3));
        await database.InsertFileAsync(mountId, r.Id, "Wolf", updatedAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(4));
        await using var scope = database.CreateScope();

        var first = FolderRepositoryAssertions.RequireSuccess(
            await ReadAsync(scope, r.Id, null, 2, ContentEntryTypeFilter.File, ContentChildrenSort.Name, false));
        Assert.Multiple(() =>
        {
            Assert.That(first.Items.Select(item => item.Name), Is.EqualTo(new[] { "Able", "Bird" }));
            Assert.That(first.Items.Single(item => item.Name == "Bird").LifecycleStatus, Is.EqualTo(ContentLifecycleStatus.Active));
            Assert.That(first.NextCursor, Is.Not.Null);
        });

        var changedAt = FolderRepositoryTestDatabase.CreatedAt.AddHours(1);
        await using (var competitor = await database.OpenConnectionAsync())
        await using (var transaction = await competitor.BeginTransactionAsync())
        {
            await competitor.ExecuteAsync("""
                UPDATE directory_entries SET lifecycle_status = 'TRASHING'::content_lifecycle_status_t
                WHERE id = @BirdId;
                UPDATE directory_entries SET name = 'Ant', normalized_name = 'ANT' WHERE id = @DoveId;

                WITH new_entries AS (
                    INSERT INTO directory_entries
                        (public_id, space_id, mount_id, parent_folder_id, entry_type, name, normalized_name,
                         lifecycle_status, created_by_user_id, version, created_at, updated_at)
                    SELECT gen_random_uuid(), (SELECT space_id FROM mounts WHERE id = @MountId), @MountId, @RId,
                           'FILE', value, UPPER(value), 'ACTIVE', @UserId, 1, @ChangedAt, @ChangedAt
                    FROM (VALUES ('Bee'), ('Cat')) AS v(value)
                    RETURNING id, mount_id
                )
                INSERT INTO files (id, mount_id, storage_provider, storage_object_key, size_bytes, mime_type, scan_status)
                SELECT id, mount_id, 'local', 'files/' || id::text, 1, 'application/octet-stream', 'PENDING'
                FROM new_entries;
                """, new
            {
                BirdId = bird.Id,
                DoveId = dove.Id,
                MountId = mountId,
                RId = r.Id,
                UserId = FolderRepositoryTestDatabase.UserId,
                ChangedAt = changedAt,
            }, transaction);
            await transaction.CommitAsync();
        }

        var second = FolderRepositoryAssertions.RequireSuccess(
            await ReadAsync(scope, r.Id, first.NextCursor, 3, ContentEntryTypeFilter.File, ContentChildrenSort.Name, false));
        Assert.Multiple(() =>
        {
            Assert.That(second.Items.Select(item => item.Name), Is.EqualTo(new[] { "Cat", "Wolf" }));
            Assert.That(second.NextCursor, Is.Null);
            Assert.That(first.Items.Single(item => item.Name == "Bird").LifecycleStatus, Is.EqualTo(ContentLifecycleStatus.Active));
        });
    }

    [Test]
    public async Task ReadActiveAsync_RP_46_DB_06_WithMalformedOrMismatchedCursors_ShouldReturnCursorInvalid()
    {
        var mountId = database!.MountId;
        var r = await database.InsertFolderAsync(mountId, null, "R");
        await database.InsertFolderAsync(mountId, r.Id, "Folder A", createdAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(1));
        await database.InsertFolderAsync(mountId, r.Id, "Folder B", createdAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(2));
        await database.InsertFileAsync(mountId, r.Id, "File A", sizeBytes: 10, createdAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(3));
        await database.InsertFileAsync(mountId, r.Id, "File B", sizeBytes: 20, createdAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(4));
        await using var scope = database.CreateScope();

        var folderTokens = new Dictionary<ContentChildrenSort, string>();
        var fileTokens = new Dictionary<ContentChildrenSort, string>();
        foreach (var sort in Enum.GetValues<ContentChildrenSort>())
        {
            var folderPage = FolderRepositoryAssertions.RequireSuccess(
                await ReadAsync(scope, r.Id, null, 1, ContentEntryTypeFilter.All, sort, false));
            folderTokens[sort] = folderPage.NextCursor!;
            var filePage = FolderRepositoryAssertions.RequireSuccess(
                await ReadAsync(scope, r.Id, null, 1, ContentEntryTypeFilter.File, sort, false));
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
            var result = await ReadAsync(scope, r.Id, cursor, 1, ContentEntryTypeFilter.All, sort, false);
            ContentRepositoryAssertions.AssertCursorInvalid(result, context);
        }
    }

    [Test]
    public async Task ReadActiveAsync_RP_46_DB_07_ShouldReadTheCommittedSnapshotWithoutTracking()
    {
        var mountId = database!.MountId;
        var r = await database.InsertFolderAsync(mountId, null, "R");
        var f = await database.InsertFileAsync(mountId, r.Id, "F");
        var changedAt = FolderRepositoryTestDatabase.CreatedAt.AddHours(1);
        await using var holder = await database.OpenConnectionAsync();
        await using var holderTransaction = await holder.BeginTransactionAsync();
        await holder.ExecuteAsync("""
            UPDATE directory_entries
            SET lifecycle_status = 'TRASHING'::content_lifecycle_status_t, updated_at = @ChangedAt
            WHERE id = @Id
            """, new { Id = f.Id, ChangedAt = changedAt }, holderTransaction);
        await using var scope = database.CreateScope();

        var first = FolderRepositoryAssertions.RequireSuccess(
            await ReadAsync(scope, r.Id, null, 50, ContentEntryTypeFilter.All, ContentChildrenSort.UpdatedAt, true)
                .WaitAsync(FolderRepositoryTestDatabase.Timeout));
        Assert.Multiple(() =>
        {
            Assert.That(first.Items, Has.Count.EqualTo(1));
            Assert.That(first.Items[0].Id, Is.EqualTo(f.Id));
            Assert.That(first.Items[0].LifecycleStatus, Is.EqualTo(ContentLifecycleStatus.Active));
            Assert.That(scope.Context.ChangeTracker.Entries(), Is.Empty);
        });

        await holderTransaction.CommitAsync();

        var second = FolderRepositoryAssertions.RequireSuccess(
            await ReadAsync(scope, r.Id, null, 50, ContentEntryTypeFilter.All, ContentChildrenSort.UpdatedAt, true));
        Assert.Multiple(() =>
        {
            Assert.That(second.Items, Is.Empty);
            Assert.That(second.NextCursor, Is.Null);
            Assert.That(first.Items[0].LifecycleStatus, Is.EqualTo(ContentLifecycleStatus.Active));
            Assert.That(scope.Context.ChangeTracker.Entries(), Is.Empty);
        });
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task ReadActiveAsync_RP_46_DB_08_WhileTableIsExclusivelyLocked_ShouldCancelOrReturnDependencyUnavailable(bool cancel)
    {
        var mountId = database!.MountId;
        var r = await database.InsertFolderAsync(mountId, null, "R");
        await database.InsertFileAsync(mountId, r.Id, "Locked file");
        await using var tableLock = await ContentRepositoryLocking.HoldTableLockAsync(database);
        await using var scope = database.CreateScope();
        using var cancellation = new CancellationTokenSource();
        var reader = await ContentRepositoryLocking.StartReaderAsync(
            scope,
            ct => ReadAsync(scope, r.Id, null, 50, ContentEntryTypeFilter.All, ContentChildrenSort.UpdatedAt, true, cancellationToken: ct),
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
    public async Task ReadActiveAsync_RP_46_DB_09_WithUnknownScanStatusLabel_ShouldPropagateConversionFailure()
    {
        await using var unknown = await ContentUnknownScanDatabase.CreateAsync(database!);
        long rId;
        await using (var sql = await unknown.OpenConnectionAsync())
        {
            rId = await sql.QuerySingleAsync<long>("""
                INSERT INTO directory_entries
                    (public_id, space_id, mount_id, parent_folder_id, entry_type, name, normalized_name,
                     lifecycle_status, created_by_user_id, version, created_at, updated_at)
                VALUES (gen_random_uuid(), @SpaceId, @MountId, NULL, 'FOLDER', 'R', 'R', 'ACTIVE', 1, 1, @Now, @Now)
                RETURNING id;
                """, new { SpaceId = unknown.SpaceId, MountId = unknown.MountId, Now = FolderRepositoryTestDatabase.CreatedAt });
            await sql.ExecuteAsync("INSERT INTO folders (id, mount_id) VALUES (@Id, @MountId)", new { Id = rId, MountId = unknown.MountId });
            await sql.ExecuteAsync("""
                WITH entry AS (
                    INSERT INTO directory_entries
                        (public_id, space_id, mount_id, parent_folder_id, entry_type, name, normalized_name,
                         lifecycle_status, created_by_user_id, version, created_at, updated_at)
                    VALUES (gen_random_uuid(), @SpaceId, @MountId, @RId, 'FILE', 'Odd', 'ODD', 'ACTIVE', 1, 1, @Now, @Now)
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
                RId = rId,
                Now = FolderRepositoryTestDatabase.CreatedAt,
            });
        }

        await using var scope = unknown.CreateScope();
        var exception = Assert.ThrowsAsync<InvalidOperationException>(
            async () => await scope.ActiveChildren.ReadActiveAsync(
                unknown.SpaceId, unknown.MountId, rId, null, 50,
                ContentEntryTypeFilter.All, ContentChildrenSort.UpdatedAt, true));
        Assert.That(exception, Is.Not.InstanceOf<NotImplementedException>());
    }

    [Test]
    public async Task ReadActiveAsync_RP_46_DB_10_WithCursorFromTheOtherGroup_ShouldResolveItAsPosition()
    {
        var mountId = database!.MountId;
        var r = await database.InsertFolderAsync(mountId, null, "R");
        var d1 = await database.InsertFolderAsync(mountId, r.Id, "D1", updatedAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(1));
        var d2 = await database.InsertFolderAsync(mountId, r.Id, "D2", updatedAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(2));
        await database.InsertFileAsync(mountId, r.Id, "F0", status: ContentLifecycleStatus.Trashing, updatedAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(3));
        var f1 = await database.InsertFileAsync(mountId, r.Id, "F1", updatedAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(4));
        var f2 = await database.InsertFileAsync(mountId, r.Id, "F2", updatedAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(5));
        await using var scope = database.CreateScope();

        foreach (var descending in new[] { false, true })
        {
            var folderPage = FolderRepositoryAssertions.RequireSuccess(
                await ReadAsync(scope, r.Id, null, 1, ContentEntryTypeFilter.All, ContentChildrenSort.Name, descending));
            var filePage = FolderRepositoryAssertions.RequireSuccess(
                await ReadAsync(scope, r.Id, null, 1, ContentEntryTypeFilter.File, ContentChildrenSort.Name, descending));
            Assert.Multiple(() =>
            {
                Assert.That(folderPage.NextCursor, Is.Not.Null);
                Assert.That(filePage.NextCursor, Is.Not.Null);
            });

            var fileFromFolderCursor = await ReadAsync(
                scope, r.Id, folderPage.NextCursor, 50, ContentEntryTypeFilter.File, ContentChildrenSort.Name, descending);
            var folderFromFileCursor = await ReadAsync(
                scope, r.Id, filePage.NextCursor, 50, ContentEntryTypeFilter.Folder, ContentChildrenSort.Name, descending);
            Assert.That(fileFromFolderCursor.IsSuccess, Is.True, fileFromFolderCursor.ToString());
            Assert.That(folderFromFileCursor.IsSuccess, Is.True, folderFromFileCursor.ToString());

            var expectedFiles = descending ? new[] { f2.Id, f1.Id } : new[] { f1.Id, f2.Id };
            Assert.Multiple(() =>
            {
                Assert.That(fileFromFolderCursor.Value.Items.Select(item => item.Id), Is.EqualTo(expectedFiles));
                Assert.That(fileFromFolderCursor.Value.NextCursor, Is.Null);
                Assert.That(folderFromFileCursor.Value.Items, Is.Empty);
                Assert.That(folderFromFileCursor.Value.NextCursor, Is.Null);
                Assert.That(folderFromFileCursor.Value.Items.Select(item => item.Id), Has.No.Member(d1.Id));
                Assert.That(folderFromFileCursor.Value.Items.Select(item => item.Id), Has.No.Member(d2.Id));
            });
        }
    }

    private Task<Result<ContentEntryReadPage>> ReadAsync(
        FolderRepositoryScope scope,
        long parentFolderId,
        string? cursor,
        int limit,
        ContentEntryTypeFilter type,
        ContentChildrenSort sort,
        bool descending,
        long? spaceId = null,
        CancellationToken cancellationToken = default) =>
        scope.ActiveChildren.ReadActiveAsync(
            spaceId ?? FolderRepositoryTestDatabase.SpaceId,
            database!.MountId,
            parentFolderId,
            cursor,
            limit,
            type,
            sort,
            descending,
            cancellationToken);

    private Task<IReadOnlyList<ContentEntryReadPage>> CollectAsync(
        FolderRepositoryScope scope,
        long parentFolderId,
        int limit,
        ContentEntryTypeFilter type,
        ContentChildrenSort sort,
        bool descending) =>
        ContentRepositoryAssertions.CollectPagesAsync(
            cursor => ReadAsync(scope, parentFolderId, cursor, limit, type, sort, descending));

    public enum SharedFolderState
    {
        AllActive,
        FolderTrashing,
        AncestorTrashing,
    }
}
