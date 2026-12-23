using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.ShareLinks;
using CloudSharp.Infrastructure.Persistence.Repositories;
using Dapper;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.ShareLinks;

/// <summary>RP-83 IShareLinkListReader의 PostgreSQL 계약이다.</summary>
[TestFixture]
[Category("Integration")]
[Category("ShareLinkRepositoryContract")]
[NonParallelizable]
public sealed class ShareLinkListReaderIntegrationTests
{
    private readonly FolderRepositoryTestDatabase database = new("cloudsharp_share_link_list_reader");
    private ShareLinkRepositoryTestData data = null!;

    [OneTimeSetUp]
    public async Task StartAsync()
    {
        await database.StartAsync();
        data = new ShareLinkRepositoryTestData(database);
    }

    [SetUp]
    public Task ResetAsync() => data.ResetAsync();

    [OneTimeTearDown]
    public async Task StopAsync() => await database.DisposeAsync();

    [Test]
    [Property("CaseId", "RP-83-DB-01")]
    public async Task ReadPageAsync_ShouldFilterByEffectiveStatusAtTheBoundary()
    {
        var target = await database.InsertFileAsync(database.MountId, null, "status-target.txt");
        var t = ShareLinkRepositoryTestData.T;
        var baseTime = t.AddHours(-2);
        var seeds = new (SeededShareLink Link, string Label, ShareLinkStatus StoredStatus)[]
        {
            (await data.InsertShareLinkAsync(target, ShareLinkStatus.Active,
                    createdAt: baseTime, updatedAt: baseTime), "A", ShareLinkStatus.Active),
            (await data.InsertShareLinkAsync(target, ShareLinkStatus.Active,
                    createdAt: baseTime.AddMinutes(1), updatedAt: baseTime.AddMinutes(1),
                    expiresAt: t), "C", ShareLinkStatus.Active),
            (await data.InsertShareLinkAsync(target, ShareLinkStatus.Active,
                    createdAt: baseTime.AddMinutes(2), updatedAt: baseTime.AddMinutes(2),
                    expiresAt: ShareLinkRepositoryTestData.AddMicroseconds(t, 1)), "B", ShareLinkStatus.Active),
            (await data.InsertShareLinkAsync(target, ShareLinkStatus.Disabled,
                    createdAt: baseTime.AddMinutes(3), updatedAt: baseTime.AddMinutes(3),
                    disabledAt: baseTime.AddMinutes(3),
                    expiresAt: ShareLinkRepositoryTestData.AddMicroseconds(t, -1)), "D", ShareLinkStatus.Disabled),
            (await data.InsertShareLinkAsync(target, ShareLinkStatus.Disabled,
                    createdAt: baseTime.AddMinutes(4), updatedAt: baseTime.AddMinutes(4),
                    disabledAt: baseTime.AddMinutes(4)), "E", ShareLinkStatus.Disabled),
            (await data.InsertShareLinkAsync(target, ShareLinkStatus.Expired,
                    createdAt: baseTime.AddMinutes(5), updatedAt: baseTime.AddMinutes(6),
                    expiresAt: baseTime.AddMinutes(6)), "X", ShareLinkStatus.Expired),
            (await data.InsertShareLinkAsync(target, ShareLinkStatus.Revoked,
                    createdAt: baseTime.AddMinutes(6), updatedAt: baseTime.AddMinutes(6),
                    revokedAt: baseTime.AddMinutes(6)), "R", ShareLinkStatus.Revoked),
            (await data.InsertShareLinkAsync(target, ShareLinkStatus.Revoked,
                    createdAt: baseTime.AddMinutes(7), updatedAt: baseTime.AddMinutes(7),
                    revokedAt: baseTime.AddMinutes(7), expiresAt: baseTime.AddMinutes(8)), "Q", ShareLinkStatus.Revoked),
        };
        var byLabel = seeds.ToDictionary(seed => seed.Label);
        await using var scope = database.CreateScope();

        var all = await ReadPageAsync(scope,
            [ShareLinkStatus.Active, ShareLinkStatus.Disabled, ShareLinkStatus.Expired, ShareLinkStatus.Revoked], 10);
        var active = await ReadPageAsync(scope, [ShareLinkStatus.Active], 10);
        var disabled = await ReadPageAsync(scope, [ShareLinkStatus.Disabled], 10);
        var expired = await ReadPageAsync(scope, [ShareLinkStatus.Expired], 10);
        var revoked = await ReadPageAsync(scope, [ShareLinkStatus.Revoked], 10);
        var activeAndDisabled = await ReadPageAsync(
            scope, [ShareLinkStatus.Active, ShareLinkStatus.Disabled], 3);

        AssertPage(all, ["A", "C", "B", "D", "E", "X", "R", "Q"], byLabel);
        AssertPage(active, ["A", "B"], byLabel);
        AssertPage(disabled, ["E"], byLabel);
        AssertPage(expired, ["C", "D", "X"], byLabel);
        AssertPage(revoked, ["R", "Q"], byLabel);
        AssertPage(activeAndDisabled, ["A", "B", "E"], byLabel);
        for (var index = 0; index < activeAndDisabled.Items.Count; index++)
        {
            var expected = index switch
            {
                0 => ShareLinkStatus.Active,
                1 => ShareLinkStatus.Active,
                _ => ShareLinkStatus.Disabled,
            };
            Assert.That(activeAndDisabled.Items[index].Link.Status, Is.EqualTo(expected));
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    [Property("CaseId", "RP-83-DB-02")]
    public async Task ReadPageAsync_ShouldPageAcrossTiesAfterBoundaryRemovalAndNewestInsert(
        bool descending)
    {
        var target = await database.InsertFileAsync(database.MountId, null, "cursor-target.txt");
        var t = ShareLinkRepositoryTestData.T;
        var tie = t.AddHours(-1);
        var l0 = await data.InsertShareLinkAsync(target, createdAt: ShareLinkRepositoryTestData.AddMicroseconds(tie, -1),
            updatedAt: ShareLinkRepositoryTestData.AddMicroseconds(tie, -1), publicId: PublicId(4), id: 1);
        var l2 = await data.InsertShareLinkAsync(target, createdAt: tie, updatedAt: tie, publicId: PublicId(2), id: 2);
        var l3 = await data.InsertShareLinkAsync(target, createdAt: tie, updatedAt: tie, publicId: PublicId(3), id: 3);
        var l1 = await data.InsertShareLinkAsync(target, createdAt: tie, updatedAt: tie, publicId: PublicId(1), id: 4);
        var l4 = await data.InsertShareLinkAsync(target, createdAt: ShareLinkRepositoryTestData.AddMicroseconds(tie, 1),
            updatedAt: ShareLinkRepositoryTestData.AddMicroseconds(tie, 1), publicId: PublicId(5), id: 5);

        await using var scope = database.CreateScope();
        var criteria = new ShareLinkListCriteria(
            database.MountId, t, [ShareLinkStatus.Active, ShareLinkStatus.Disabled],
            null, null, null, 2, descending);
        var first = ShareLinkRepositoryAssertions.RequireSuccess(
            await scope.ShareLinkList.ReadPageAsync(criteria));
        var expectedFirst = descending ? new[] { l4.PublicId, l3.PublicId } : new[] { l0.PublicId, l1.PublicId };
        Assert.Multiple(() =>
        {
            Assert.That(first.Items.Select(item => item.Link.PublicId), Is.EqualTo(expectedFirst));
            Assert.That(first.NextCursor, Is.Not.Null);
        });

        var boundary = descending ? l3 : l1;
        var newCreatedAt = t;
        var newPublicId = PublicId(6);
        var newTokenHash = "new-token-hash-" + Guid.NewGuid().ToString("N");
        await using (var sql = await database.OpenConnectionAsync())
        await using (var transaction = await sql.BeginTransactionAsync())
        {
            await sql.ExecuteAsync("""
                UPDATE share_links
                SET status = 'REVOKED'::share_link_status_t, revoked_at = @Now,
                    version = version + 1, updated_at = @Now
                WHERE id = @Id;
                """, new { Now = t, boundary.Id }, transaction);
            await data.InsertShareLinkAsync(
                target,
                ShareLinkStatus.Active,
                createdAt: newCreatedAt,
                updatedAt: newCreatedAt,
                publicId: newPublicId,
                tokenHash: newTokenHash,
                connection: sql,
                transaction: transaction);
            await transaction.CommitAsync();
        }

        var pages = new List<ShareLinkReadPage> { first };
        var cursor = first.NextCursor;
        for (var index = 0; cursor is not null && index < 100; index++)
        {
            var page = ShareLinkRepositoryAssertions.RequireSuccess(
                await scope.ShareLinkList.ReadPageAsync(criteria with { Cursor = cursor }));
            pages.Add(page);
            cursor = page.NextCursor;
        }

        var expectedPages = descending
            ? new[]
            {
                new[] { l4.PublicId, l3.PublicId },
                new[] { l2.PublicId, l1.PublicId },
                new[] { l0.PublicId },
            }
            : new[]
            {
                new[] { l0.PublicId, l1.PublicId },
                new[] { l2.PublicId, l3.PublicId },
                new[] { l4.PublicId, newPublicId },
            };
        Assert.Multiple(() =>
        {
            Assert.That(pages, Has.Count.EqualTo(expectedPages.Length));
            for (var index = 0; index < expectedPages.Length; index++)
            {
                Assert.That(pages[index].Items.Select(item => item.Link.PublicId),
                    Is.EqualTo(expectedPages[index]), $"Page {index}");
                Assert.That(pages[index].NextCursor is null, Is.EqualTo(index == expectedPages.Length - 1),
                    $"NextCursor on page {index}");
            }
        });
        var allIds = pages.SelectMany(page => page.Items).Select(item => item.Link.PublicId).ToArray();
        Assert.That(allIds.Distinct().Count(), Is.EqualTo(allIds.Length));
        if (descending)
        {
            Assert.That(allIds, Has.No.Member(newPublicId));
        }
        else
        {
            Assert.That(allIds, Has.Member(newPublicId));
        }
    }

    [Test]
    [Property("CaseId", "RP-83-DB-03")]
    public async Task ReadPageAsync_ShouldApplyFiltersMapItemsAndUseOneCommandRegardlessOfCount()
    {
        await data.SetUserProfileAsync(FolderRepositoryTestDatabase.UserId, "User U");
        await data.SetUserProfileAsync(FolderRepositoryTestDatabase.OtherUserId, displayName: null, userName: "creator-v");
        var t = ShareLinkRepositoryTestData.T;
        var fileF = await database.InsertFileAsync(
            database.MountId,
            null,
            "trashed-target.txt",
            status: ContentLifecycleStatus.Trashed,
            createdAt: t.AddHours(-2),
            updatedAt: t.AddHours(-1),
            trashedAt: t.AddHours(-1));
        var folderD = await database.InsertFolderAsync(database.MountId, null, "folder-target");
        var fileX = await database.InsertFileAsync(database.OtherMountId, null, "other-mount-target.txt");

        var linkUF = await data.InsertShareLinkAsync(
            fileF, title: "U on F", createdByUserId: FolderRepositoryTestDatabase.UserId,
            createdAt: t.AddHours(-3), updatedAt: t.AddHours(-1), version: 3);
        var linkVF = await data.InsertShareLinkAsync(
            fileF, title: "V on F", createdByUserId: FolderRepositoryTestDatabase.OtherUserId,
            createdAt: t.AddHours(-2), updatedAt: t.AddHours(-1), version: 2);
        var linkUD = await data.InsertShareLinkAsync(
            folderD, title: "U on D", createdByUserId: FolderRepositoryTestDatabase.UserId,
            createdAt: t.AddHours(-1), updatedAt: t.AddHours(-1), version: 1);
        var linkUX = await data.InsertShareLinkAsync(
            fileX, title: "U on X", createdByUserId: FolderRepositoryTestDatabase.UserId,
            createdAt: t.AddHours(-1), updatedAt: t.AddHours(-1));

        await using var sql = await database.OpenConnectionAsync();
        var rows = (await data.ReadShareLinksAsync(sql)).ToDictionary(row => row.Id);
        var entries = new Dictionary<long, EntryRow>
        {
            [fileF.Id] = await FolderRepositoryAssertions.ReadEntryAsync(sql, fileF.Id),
            [folderD.Id] = await FolderRepositoryAssertions.ReadEntryAsync(sql, folderD.Id),
        };
        var users = new Dictionary<long, ShareLinkUserRow>
        {
            [FolderRepositoryTestDatabase.UserId] = await data.ReadUserAsync(sql, FolderRepositoryTestDatabase.UserId),
            [FolderRepositoryTestDatabase.OtherUserId] =
                await data.ReadUserAsync(sql, FolderRepositoryTestDatabase.OtherUserId),
        };
        var (spacePublicId, mountPublicId) = await data.ReadLocationAsync(sql, database.MountId);
        await using var scope = database.CreateScope();
        using var recorder = new NpgsqlCommandRecorder();

        var all = await ReadOnceAsync(scope, recorder, Criteria());
        var targetF = await ReadOnceAsync(scope, recorder, Criteria(targetPublicId: fileF.PublicId));
        var targetD = await ReadOnceAsync(scope, recorder, Criteria(targetPublicId: folderD.PublicId));
        var creatorU = await ReadOnceAsync(scope, recorder,
            Criteria(createdByUserId: FolderRepositoryTestDatabase.UserId));
        var targetFAndU = await ReadOnceAsync(scope, recorder,
            Criteria(targetPublicId: fileF.PublicId, createdByUserId: FolderRepositoryTestDatabase.UserId));
        var targetX = await ReadOnceAsync(scope, recorder, Criteria(targetPublicId: fileX.PublicId));
        var missingTarget = await ReadOnceAsync(scope, recorder, Criteria(targetPublicId: Guid.CreateVersion7()));

        Assert.Multiple(() =>
        {
            Assert.That(all.Items.Select(item => item.Link.PublicId), Is.EquivalentTo(new[]
            {
                linkUF.PublicId, linkVF.PublicId, linkUD.PublicId,
            }));
            Assert.That(all.NextCursor, Is.Null);
            Assert.That(targetF.Items.Select(item => item.Link.PublicId),
                Is.EquivalentTo(new[] { linkUF.PublicId, linkVF.PublicId }));
            Assert.That(targetD.Items.Select(item => item.Link.PublicId), Is.EqualTo(new[] { linkUD.PublicId }));
            Assert.That(creatorU.Items.Select(item => item.Link.PublicId),
                Is.EquivalentTo(new[] { linkUF.PublicId, linkUD.PublicId }));
            Assert.That(targetFAndU.Items.Select(item => item.Link.PublicId),
                Is.EqualTo(new[] { linkUF.PublicId }));
            Assert.That(targetX.Items, Is.Empty);
            Assert.That(targetX.NextCursor, Is.Null);
            Assert.That(missingTarget.Items, Is.Empty);
            Assert.That(missingTarget.NextCursor, Is.Null);
        });
        foreach (var page in new[] { all, targetF, targetD, creatorU, targetFAndU })
        {
            Assert.That(page.NextCursor, Is.Null);
            foreach (var item in page.Items)
            {
                var row = rows[item.Link.Id];
                var targetId = row.FileId ?? row.FolderId!.Value;
                ShareLinkRepositoryAssertions.AssertReadSnapshotMatchesRow(
                    item, row, entries[targetId], users[row.CreatedByUserId], spacePublicId, mountPublicId);
            }
        }

        var linkVFItem = all.Items.Single(item => item.Link.PublicId == linkVF.PublicId);
        Assert.That(linkVFItem.CreatedByDisplayName, Is.Null);
        ShareLinkRepositoryAssertions.AssertNoTracking(scope);
    }

    [Test]
    [Property("CaseId", "RP-83-DB-04")]
    public async Task ReadPageAsync_ShouldRejectMalformedAndSortlessTokensWithCursorInvalid()
    {
        var target = await database.InsertFileAsync(database.MountId, null, "token-target.txt");
        var seeded = await data.InsertShareLinkAsync(target);
        var malformed = "not-a-cursor";
        var missingSort = KeysetCursor.Issue(seeded.PublicId, sortValue: null);
        await using var scope = database.CreateScope();

        var malformedResult = await scope.ShareLinkList.ReadPageAsync(Criteria() with { Cursor = malformed });
        var missingSortResult = await scope.ShareLinkList.ReadPageAsync(Criteria() with { Cursor = missingSort });

        ShareLinkRepositoryAssertions.AssertCursorInvalid(malformedResult, "malformed token");
        ShareLinkRepositoryAssertions.AssertCursorInvalid(missingSortResult, "token without sort time");
    }

    [TestCaseSource(nameof(MixedStatusPages))]
    [Property("CaseId", "RP-83-DB-05")]
    public async Task ReadPageAsync_ShouldKeepOneOrderAcrossStatusesWhilePaging(
        ShareLinkStatus[] statuses, int limit, bool descending)
    {
        var target = await database.InsertFileAsync(database.MountId, null, "mixed-target.txt");
        var t = ShareLinkRepositoryTestData.T;
        var tie = t.AddHours(-1);
        // 번호는 PublicId 순서다. 1~5는 상태가 다르고 생성 시각이 같으며, 내부 ID는 PublicId와 반대 순서다.
        var seeds = new (int Ordinal, ShareLinkStatus Stored, ShareLinkStatus Effective, DateTimeOffset CreatedAt, DateTimeOffset? ExpiresAt)[]
        {
            (1, ShareLinkStatus.Active, ShareLinkStatus.Active, tie, null),
            (2, ShareLinkStatus.Disabled, ShareLinkStatus.Disabled, tie, t.AddHours(1)),
            (3, ShareLinkStatus.Expired, ShareLinkStatus.Expired, tie, t.AddMinutes(-30)),
            (4, ShareLinkStatus.Active, ShareLinkStatus.Expired, tie, t),
            (5, ShareLinkStatus.Revoked, ShareLinkStatus.Revoked, tie, null),
            (6, ShareLinkStatus.Active, ShareLinkStatus.Active, t.AddHours(-2), t.AddHours(1)),
            (7, ShareLinkStatus.Disabled, ShareLinkStatus.Expired, t.AddHours(-3), t.AddMinutes(-1)),
            (8, ShareLinkStatus.Expired, ShareLinkStatus.Expired, t.AddHours(-4), t.AddMinutes(-2)),
            (9, ShareLinkStatus.Revoked, ShareLinkStatus.Revoked, t.AddMinutes(-10), t.AddMinutes(-5)),
        };
        foreach (var seed in seeds)
        {
            await data.InsertShareLinkAsync(target, seed.Stored, createdAt: seed.CreatedAt,
                updatedAt: seed.Stored == ShareLinkStatus.Expired ? seed.ExpiresAt : seed.CreatedAt,
                expiresAt: seed.ExpiresAt, publicId: PublicId(seed.Ordinal), id: 100 - seed.Ordinal);
        }

        var ascending = seeds.Where(seed => statuses.Contains(seed.Effective))
            .OrderBy(seed => seed.CreatedAt).ThenBy(seed => seed.Ordinal)
            .Select(seed => PublicId(seed.Ordinal)).ToArray();
        var expectedPages = (descending ? ascending.Reverse() : ascending).Chunk(limit).ToArray();
        await using var scope = database.CreateScope();
        using var recorder = new NpgsqlCommandRecorder();
        var criteria = Criteria(statuses, limit: limit) with { Descending = descending };

        for (var index = 0; index < expectedPages.Length; index++)
        {
            var page = await ReadOnceAsync(scope, recorder, criteria);
            Assert.Multiple(() =>
            {
                Assert.That(page.Items.Select(item => item.Link.PublicId), Is.EqualTo(expectedPages[index]), $"Page {index}");
                Assert.That(page.NextCursor is null, Is.EqualTo(index == expectedPages.Length - 1), $"NextCursor on page {index}");
            });
            criteria = criteria with { Cursor = page.NextCursor };
        }
    }

    private static IEnumerable<TestCaseData> MixedStatusPages()
    {
        ShareLinkStatus[][] sets =
        [
            [ShareLinkStatus.Active, ShareLinkStatus.Disabled, ShareLinkStatus.Expired, ShareLinkStatus.Revoked],
            [ShareLinkStatus.Expired],
            [ShareLinkStatus.Revoked, ShareLinkStatus.Active, ShareLinkStatus.Active],
        ];
        return from statuses in sets
               from limit in new[] { 1, 2 }
               from newestFirst in new[] { false, true }
               select new TestCaseData(statuses, limit, newestFirst)
                   .SetArgDisplayNames(string.Join("+", statuses), $"limit {limit}", newestFirst ? "descending" : "ascending");
    }

    private ShareLinkListCriteria Criteria(
        IReadOnlyList<ShareLinkStatus>? statuses = null,
        Guid? targetPublicId = null,
        long? createdByUserId = null,
        int limit = 50) =>
        new(database.MountId, ShareLinkRepositoryTestData.T,
            statuses ?? [ShareLinkStatus.Active, ShareLinkStatus.Disabled],
            targetPublicId, createdByUserId, Cursor: null, limit, Descending: false);

    private async Task<ShareLinkReadPage> ReadPageAsync(
        FolderRepositoryScope scope,
        IReadOnlyList<ShareLinkStatus> statuses,
        int limit) =>
        ShareLinkRepositoryAssertions.RequireSuccess(
            await scope.ShareLinkList.ReadPageAsync(Criteria(statuses, limit: limit)));

    private async Task<ShareLinkReadPage> ReadOnceAsync(
        FolderRepositoryScope scope,
        NpgsqlCommandRecorder recorder,
        ShareLinkListCriteria criteria)
    {
        recorder.Clear();
        var result = await scope.ShareLinkList.ReadPageAsync(criteria);
        Assert.Multiple(() =>
        {
            Assert.That(recorder.CommandCount, Is.EqualTo(1), result.ToString());
            Assert.That(recorder.Statements, Has.Count.EqualTo(1), result.ToString());
        });
        return ShareLinkRepositoryAssertions.RequireSuccess(result);
    }

    private static void AssertPage(
        ShareLinkReadPage page,
        string[] expectedLabels,
        IReadOnlyDictionary<string, (SeededShareLink Link, string Label, ShareLinkStatus StoredStatus)> byLabel)
    {
        Assert.Multiple(() =>
        {
            Assert.That(page.Items.Select(item => item.Link.PublicId),
                Is.EqualTo(expectedLabels.Select(label => byLabel[label].Link.PublicId)));
            Assert.That(page.NextCursor, Is.Null);
        });
        for (var index = 0; index < expectedLabels.Length; index++)
        {
            Assert.That(page.Items[index].Link.Status,
                Is.EqualTo(byLabel[expectedLabels[index]].StoredStatus),
                $"Stored status for {expectedLabels[index]}");
        }
    }

    private static Guid PublicId(int ordinal) =>
        Guid.Parse($"00000000-0000-7000-8000-{ordinal:D12}");
}
