using System.Buffers.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CloudSharp.Core.Abstractions.Persistence.Tags;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Tags;
using CloudSharp.Core.UseCases.Tags.Listings;
using Dapper;
using FluentResults;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Tags;

/// <summary>RP-48 ITagListReader.ReadPageAsync의 PostgreSQL 계약이다.</summary>
[TestFixture]
[Explicit]
[Category("Integration")]
[Category("TagRepositoryContract")]
[NonParallelizable]
public sealed class TagListReaderIntegrationTests
{
    private FolderRepositoryTestDatabase? database;
    private TagRepositoryTestData? data;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        TagRepositoryContractGate.EnsureEnabled();
        database = new FolderRepositoryTestDatabase("cloudsharp_tag_list_reader_tests");
        await database.StartAsync();
        data = new TagRepositoryTestData(database);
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
    public async Task ReadPageAsync_RP_48_DB_01_WithNameSortAndBothDirections_ShouldPageActiveTagsInSpace()
    {
        // 이름 역순으로 저장해 정렬이 저장 순서에 기대지 않음을 확인한다.
        var cedar = await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId, "cedar", color: "#333333", version: 4,
            createdAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(2),
            updatedAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(10));
        var bravo = await data.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId, "Bravo", color: "#222222", version: 3,
            createdAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(1),
            updatedAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(9));
        var alpha = await data.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId, "alpha", color: "#111111", version: 2,
            createdAt: FolderRepositoryTestDatabase.CreatedAt,
            updatedAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(8));
        var deletedAt = FolderRepositoryTestDatabase.CreatedAt.AddMinutes(30);
        await data.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            "azure",
            status: TagStatus.Deleted,
            createdAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(3),
            updatedAt: FolderRepositoryTestDatabase.CreatedAt.AddHours(1),
            deletedAt: deletedAt);
        await data.InsertTagAsync(FolderRepositoryTestDatabase.OtherSpaceId, "beta");
        await using var sql = await database!.OpenConnectionAsync();
        var rows = await data.ReadTagsAsync(sql);
        await using var scope = database.CreateScope();

        var ascFirst = FolderRepositoryAssertions.RequireSuccess(await ReadPageAsync(scope, null, 2, TagListSort.Name, false));
        var ascSecond = FolderRepositoryAssertions.RequireSuccess(
            await ReadPageAsync(scope, ascFirst.NextCursor, 2, TagListSort.Name, false));
        var descFirst = FolderRepositoryAssertions.RequireSuccess(await ReadPageAsync(scope, null, 2, TagListSort.Name, true));
        var descSecond = FolderRepositoryAssertions.RequireSuccess(
            await ReadPageAsync(scope, descFirst.NextCursor, 2, TagListSort.Name, true));

        Assert.Multiple(() =>
        {
            Assert.That(ascFirst.Items.Select(tag => tag.Name), Is.EqualTo(new[] { "alpha", "Bravo" }));
            Assert.That(ascFirst.NextCursor, Is.Not.Null);
            Assert.That(ascSecond.Items.Select(tag => tag.Name), Is.EqualTo(new[] { "cedar" }));
            Assert.That(ascSecond.NextCursor, Is.Null);
            Assert.That(descFirst.Items.Select(tag => tag.Name), Is.EqualTo(new[] { "cedar", "Bravo" }));
            Assert.That(descFirst.NextCursor, Is.Not.Null);
            Assert.That(descSecond.Items.Select(tag => tag.Name), Is.EqualTo(new[] { "alpha" }));
            Assert.That(descSecond.NextCursor, Is.Null);
            Assert.That(scope.Context.ChangeTracker.Entries(), Is.Empty);
        });
        foreach (var tag in ascFirst.Items.Concat(ascSecond.Items).Concat(descFirst.Items).Concat(descSecond.Items))
        {
            var row = rows.Single(candidate => candidate.PublicId == tag.PublicId);
            TagRepositoryTestData.AssertTagMatchesRow(tag, row);
        }

        var expected = new[] { alpha, bravo, cedar };
        Assert.That(rows.Where(row => row.SpaceId == FolderRepositoryTestDatabase.SpaceId
            && row.Status == FolderRepositoryTestDatabase.ToLabel(TagStatus.Active))
            .Select(row => row.PublicId), Is.EquivalentTo(expected.Select(tag => tag.PublicId)));
    }

    [Test]
    public async Task ReadPageAsync_RP_48_DB_02_WithEqualCreatedAt_ShouldUsePublicIdTieBreakerInBothDirections()
    {
        var tiedAt = FolderRepositoryTestDatabase.CreatedAt.AddHours(1);
        var firstPublicId = Guid.Parse("00000000-0000-7000-8000-000000000011");
        var secondPublicId = Guid.Parse("00000000-0000-7000-8000-000000000012");
        var thirdPublicId = Guid.Parse("00000000-0000-7000-8000-000000000013");
        // 내부 ID는 T2 < T3 < T1이지만 정렬은 PublicId를 따른다.
        var t2 = await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId, "T2", id: 1, publicId: secondPublicId, createdAt: tiedAt);
        var t3 = await data.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId, "T3", id: 2, publicId: thirdPublicId, createdAt: tiedAt);
        var t1 = await data.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId, "T1", id: 3, publicId: firstPublicId, createdAt: tiedAt);
        var t0 = await data.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId, "T0", id: 4, createdAt: tiedAt.AddTicks(-10));
        var t4 = await data.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId, "T4", id: 5, createdAt: tiedAt.AddTicks(10));
        await using var scope = database!.CreateScope();

        var ascPages = await ReadAllPagesAsync(scope, TagListSort.CreatedAt, descending: false, limit: 2);
        var descPages = await ReadAllPagesAsync(scope, TagListSort.CreatedAt, descending: true, limit: 2);

        Assert.Multiple(() =>
        {
            Assert.That(ascPages[0].Items.Select(tag => tag.Id), Is.EqualTo(new[] { t0.Id, t1.Id }));
            Assert.That(ascPages[1].Items.Select(tag => tag.Id), Is.EqualTo(new[] { t2.Id, t3.Id }));
            Assert.That(ascPages[2].Items.Select(tag => tag.Id), Is.EqualTo(new[] { t4.Id }));
            Assert.That(ascPages[0].NextCursor, Is.Not.Null);
            Assert.That(ascPages[1].NextCursor, Is.Not.Null);
            Assert.That(ascPages[2].NextCursor, Is.Null);
            Assert.That(descPages[0].Items.Select(tag => tag.Id), Is.EqualTo(new[] { t4.Id, t3.Id }));
            Assert.That(descPages[1].Items.Select(tag => tag.Id), Is.EqualTo(new[] { t2.Id, t1.Id }));
            Assert.That(descPages[2].Items.Select(tag => tag.Id), Is.EqualTo(new[] { t0.Id }));
            Assert.That(descPages[0].NextCursor, Is.Not.Null);
            Assert.That(descPages[1].NextCursor, Is.Not.Null);
            Assert.That(descPages[2].NextCursor, Is.Null);
        });
        Assert.Multiple(() =>
        {
            Assert.That(ascPages.SelectMany(page => page.Items).Select(tag => tag.Id).Distinct().Count(), Is.EqualTo(5));
            Assert.That(descPages.SelectMany(page => page.Items).Select(tag => tag.Id).Distinct().Count(), Is.EqualTo(5));
        });
    }

    [TestCase(1, 0)]
    [TestCase(1, 1)]
    [TestCase(1, 2)]
    [TestCase(100, 0)]
    [TestCase(100, 100)]
    [TestCase(100, 101)]
    public async Task ReadPageAsync_RP_48_DB_03_WithLimitBoundaries_ShouldPageOnlySpaceActiveTags(
        int limit,
        int activeCount)
    {
        var active = await data!.InsertActiveTagsAsync(FolderRepositoryTestDatabase.SpaceId, activeCount, FolderRepositoryTestDatabase.CreatedAt);
        await data.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "Deleted tag", status: TagStatus.Deleted);
        await data.InsertTagAsync(FolderRepositoryTestDatabase.OtherSpaceId, "Foreign tag");
        await using var scope = database!.CreateScope();

        var first = FolderRepositoryAssertions.RequireSuccess(await ReadPageAsync(scope, null, limit, TagListSort.CreatedAt, true));

        if (activeCount == 0)
        {
            Assert.Multiple(() =>
            {
                Assert.That(first.Items, Is.Empty);
                Assert.That(first.NextCursor, Is.Null);
            });
            return;
        }

        if (activeCount == limit)
        {
            Assert.Multiple(() =>
            {
                Assert.That(first.Items.Select(tag => tag.Id), Is.EquivalentTo(active.Select(tag => tag.Id)));
                Assert.That(first.Items, Has.Count.EqualTo(limit));
                Assert.That(first.NextCursor, Is.Null);
            });
            return;
        }

        Assert.That(first.NextCursor, Is.Not.Null);
        var second = FolderRepositoryAssertions.RequireSuccess(
            await ReadPageAsync(scope, first.NextCursor, limit, TagListSort.CreatedAt, true));
        var all = first.Items.Concat(second.Items).ToArray();
        Assert.Multiple(() =>
        {
            Assert.That(first.Items, Has.Count.EqualTo(limit));
            Assert.That(second.Items, Has.Count.EqualTo(1));
            Assert.That(second.NextCursor, Is.Null);
            Assert.That(all.Select(tag => tag.Id), Is.EquivalentTo(active.Select(tag => tag.Id)));
            Assert.That(all.Select(tag => tag.Id).Distinct().Count(), Is.EqualTo(activeCount));
        });
    }

    [Test]
    public async Task ReadPageAsync_RP_48_DB_04_AfterConcurrentInsertDeleteAndMerge_ShouldContinueFromTokenPosition()
    {
        var start = FolderRepositoryTestDatabase.CreatedAt;
        var tags = new List<SeededTag>();
        for (var index = 1; index <= 5; index++)
        {
            tags.Add(await data!.InsertTagAsync(
                FolderRepositoryTestDatabase.SpaceId,
                $"T{index}",
                createdAt: start.AddMinutes(index),
                updatedAt: start.AddMinutes(index)));
        }

        var t1 = tags[0];
        var t2 = tags[1];
        var t3 = tags[2];
        var t4 = tags[3];
        var t5 = tags[4];
        await using var scope = database!.CreateScope();
        var first = FolderRepositoryAssertions.RequireSuccess(await ReadPageAsync(scope, null, 2, TagListSort.CreatedAt, true));
        Assert.Multiple(() =>
        {
            Assert.That(first.Items.Select(tag => tag.Id), Is.EqualTo(new[] { t5.Id, t4.Id }));
            Assert.That(first.NextCursor, Is.Not.Null);
        });

        var changedAt = start.AddHours(1);
        await using (var competitor = await database.OpenConnectionAsync())
        await using (var transaction = await competitor.BeginTransactionAsync())
        {
            await competitor.ExecuteAsync("""
                INSERT INTO tags
                    (public_id, space_id, name, normalized_name, color, status, created_by_user_id, version, created_at, updated_at)
                VALUES
                    (@PublicId, @SpaceId, 'T6', 'T6', @Color, 'ACTIVE', @UserId, 1, @CreatedAt, @CreatedAt);
                UPDATE tags
                SET status = 'DELETED'::tag_status_t, deleted_at = @ChangedAt, updated_at = @ChangedAt, version = version + 1
                WHERE id = @T4Id;
                UPDATE tags
                SET status = 'DELETED'::tag_status_t, deleted_at = @ChangedAt, updated_at = @ChangedAt, version = version + 1
                WHERE id = @T5Id;
                """, new
            {
                PublicId = Guid.CreateVersion7(),
                SpaceId = FolderRepositoryTestDatabase.SpaceId,
                Color = TagRepositoryTestData.DefaultColor,
                UserId = FolderRepositoryTestDatabase.UserId,
                CreatedAt = start.AddMinutes(6),
                ChangedAt = changedAt,
                T4Id = t4.Id,
                T5Id = t5.Id,
            }, transaction);
            await transaction.CommitAsync();
        }

        var second = FolderRepositoryAssertions.RequireSuccess(
            await ReadPageAsync(scope, first.NextCursor, 2, TagListSort.CreatedAt, true));
        var third = FolderRepositoryAssertions.RequireSuccess(
            await ReadPageAsync(scope, second.NextCursor, 2, TagListSort.CreatedAt, true));

        Assert.Multiple(() =>
        {
            Assert.That(second.Items.Select(tag => tag.Id), Is.EqualTo(new[] { t3.Id, t2.Id }));
            Assert.That(second.NextCursor, Is.Not.Null);
            Assert.That(third.Items.Select(tag => tag.Id), Is.EqualTo(new[] { t1.Id }));
            Assert.That(third.NextCursor, Is.Null);
        });
    }

    [Test]
    public async Task ReadPageAsync_RP_48_DB_05_AfterConcurrentRenamesAndInserts_ShouldContinueAfterNamedPosition()
    {
        await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId, "Able", createdAt: FolderRepositoryTestDatabase.CreatedAt);
        var bird = await data.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId, "Bird", createdAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(1));
        var dove = await data.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId, "Dove", createdAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(2));
        await data.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId, "Wolf", createdAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(3));
        await using var scope = database!.CreateScope();
        var first = FolderRepositoryAssertions.RequireSuccess(await ReadPageAsync(scope, null, 2, TagListSort.Name, false));
        Assert.Multiple(() =>
        {
            Assert.That(first.Items.Select(tag => tag.Name), Is.EqualTo(new[] { "Able", "Bird" }));
            Assert.That(first.NextCursor, Is.Not.Null);
        });

        var changedAt = FolderRepositoryTestDatabase.CreatedAt.AddHours(1);
        await using (var competitor = await database.OpenConnectionAsync())
        await using (var transaction = await competitor.BeginTransactionAsync())
        {
            await competitor.ExecuteAsync("""
                UPDATE tags
                SET name = 'Axe', normalized_name = 'AXE', version = version + 1, updated_at = @ChangedAt
                WHERE id = @BirdId;
                UPDATE tags
                SET name = 'Ant', normalized_name = 'ANT', version = version + 1, updated_at = @ChangedAt
                WHERE id = @DoveId;
                INSERT INTO tags
                    (public_id, space_id, name, normalized_name, color, status, created_by_user_id, version, created_at, updated_at)
                VALUES
                    (@BentPublicId, @SpaceId, 'Bent', 'BENT', @Color, 'ACTIVE', @UserId, 1, @ChangedAt, @ChangedAt),
                    (@CatPublicId, @SpaceId, 'Cat', 'CAT', @Color, 'ACTIVE', @UserId, 1, @ChangedAt, @ChangedAt);
                """, new
            {
                ChangedAt = changedAt,
                BirdId = bird.Id,
                DoveId = dove.Id,
                BentPublicId = Guid.CreateVersion7(),
                CatPublicId = Guid.CreateVersion7(),
                SpaceId = FolderRepositoryTestDatabase.SpaceId,
                Color = TagRepositoryTestData.DefaultColor,
                UserId = FolderRepositoryTestDatabase.UserId,
            }, transaction);
            await transaction.CommitAsync();
        }

        var second = FolderRepositoryAssertions.RequireSuccess(
            await ReadPageAsync(scope, first.NextCursor, 2, TagListSort.Name, false));

        Assert.Multiple(() =>
        {
            Assert.That(second.Items.Select(tag => tag.Name), Is.EqualTo(new[] { "Cat", "Wolf" }));
            Assert.That(second.NextCursor, Is.Null);
        });
    }

    [Test]
    public async Task ReadPageAsync_RP_48_DB_06_WithMalformedOrMismatchedCursors_ShouldReturnCursorInvalid()
    {
        await data!.InsertActiveTagsAsync(FolderRepositoryTestDatabase.SpaceId, 3, FolderRepositoryTestDatabase.CreatedAt);
        await using var scope = database!.CreateScope();
        var namePage = FolderRepositoryAssertions.RequireSuccess(await ReadPageAsync(scope, null, 1, TagListSort.Name, false));
        var createdAtPage = FolderRepositoryAssertions.RequireSuccess(await ReadPageAsync(scope, null, 1, TagListSort.CreatedAt, true));
        Assert.Multiple(() =>
        {
            Assert.That(namePage.NextCursor, Is.Not.Null);
            Assert.That(createdAtPage.NextCursor, Is.Not.Null);
        });

        var nameCursor = namePage.NextCursor!;
        var createdAtCursor = createdAtPage.NextCursor!;
        var unparseable = "not-a-cursor";
        var unsupportedVersion = MutateCursor(nameCursor, SetUnsupportedVersion);
        var missingSortValue = MutateCursor(nameCursor, RemoveSortValue);
        var missingPublicId = MutateCursor(nameCursor, RemovePublicId);

        var calls = new (string Name, Func<Task<Result<TagReadPage>>> Call)[]
        {
            ("unparseable", () => ReadPageAsync(scope, unparseable, 1, TagListSort.Name, false)),
            ("unsupported version", () => ReadPageAsync(scope, unsupportedVersion, 1, TagListSort.Name, false)),
            ("missing sort value", () => ReadPageAsync(scope, missingSortValue, 1, TagListSort.Name, false)),
            ("missing public id", () => ReadPageAsync(scope, missingPublicId, 1, TagListSort.Name, false)),
            ("name cursor for created-at sort", () => ReadPageAsync(scope, nameCursor, 1, TagListSort.CreatedAt, false)),
            ("created-at cursor for name sort", () => ReadPageAsync(scope, createdAtCursor, 1, TagListSort.Name, false)),
        };

        foreach (var (name, call) in calls)
        {
            var result = await call();
            Assert.Multiple(() =>
            {
                Assert.That(result.IsFailed, Is.True, name);
                Assert.That(
                    result.Errors.Any(error =>
                        error.Metadata.TryGetValue(CloudSharpError.ErrorCodeMetadataKey, out var code)
                        && code is string value
                        && value == ErrorCodes.Common.CursorInvalid),
                    Is.True,
                    $"{name}: {result}");
            });
        }
    }

    [Test]
    public async Task ReadPageAsync_RP_48_DB_07_WhileTagIsLockedForUpdate_ShouldReadWithoutWaitingAndRefreshAfterCommit()
    {
        var seeded = await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId, "Before", createdAt: FolderRepositoryTestDatabase.CreatedAt);
        var renamedAt = FolderRepositoryTestDatabase.CreatedAt.AddHours(1);
        await using var blocker = await database!.OpenConnectionAsync();
        await using var blockerTransaction = await blocker.BeginTransactionAsync();
        await blocker.ExecuteAsync(
            "SELECT id FROM tags WHERE id = @Id FOR UPDATE", new { Id = seeded.Id }, blockerTransaction);
        await blocker.ExecuteAsync("""
            UPDATE tags
            SET name = 'After', normalized_name = 'AFTER', version = 2, updated_at = @RenamedAt
            WHERE id = @Id
            """, new { Id = seeded.Id, RenamedAt = renamedAt }, blockerTransaction);
        await using var scope = database.CreateScope();

        var first = FolderRepositoryAssertions.RequireSuccess(
            await ReadPageAsync(scope, null, 50, TagListSort.CreatedAt, true)
                .WaitAsync(FolderRepositoryTestDatabase.Timeout));

        Assert.Multiple(() =>
        {
            Assert.That(first.Items, Has.Count.EqualTo(1));
            Assert.That(first.Items[0].Id, Is.EqualTo(seeded.Id));
            Assert.That(first.Items[0].Name, Is.EqualTo("Before"));
            Assert.That(first.Items[0].Version, Is.EqualTo(1));
            Assert.That(first.NextCursor, Is.Null);
            Assert.That(scope.Context.ChangeTracker.Entries(), Is.Empty);
        });

        await blockerTransaction.CommitAsync();

        var second = FolderRepositoryAssertions.RequireSuccess(await ReadPageAsync(scope, null, 50, TagListSort.CreatedAt, true));
        Assert.Multiple(() =>
        {
            Assert.That(second.Items, Has.Count.EqualTo(1));
            Assert.That(second.Items[0].Id, Is.EqualTo(seeded.Id));
            Assert.That(second.Items[0].Name, Is.EqualTo("After"));
            Assert.That(second.Items[0].Version, Is.EqualTo(2));
            Assert.That(first.Items[0].Name, Is.EqualTo("Before"));
            Assert.That(first.Items[0].Version, Is.EqualTo(1));
            Assert.That(second.Items[0], Is.Not.SameAs(first.Items[0]));
            Assert.That(scope.Context.ChangeTracker.Entries(), Is.Empty);
        });
    }

    private async Task<IReadOnlyList<TagReadPage>> ReadAllPagesAsync(
        FolderRepositoryScope scope,
        TagListSort sort,
        bool descending,
        int limit)
    {
        var pages = new List<TagReadPage>();
        string? cursor = null;
        do
        {
            var page = FolderRepositoryAssertions.RequireSuccess(
                await ReadPageAsync(scope, cursor, limit, sort, descending));
            pages.Add(page);
            cursor = page.NextCursor;
        }
        while (cursor is not null);

        return pages;
    }

    private static Task<Result<TagReadPage>> ReadPageAsync(
        FolderRepositoryScope scope,
        string? cursor,
        int limit,
        TagListSort sort,
        bool descending) =>
        scope.TagLists.ReadPageAsync(FolderRepositoryTestDatabase.SpaceId, cursor, limit, sort, descending);

    /// <summary>
    /// 유효한 cursor의 버전·정렬 값·PublicId 위치 토큰 payload를 변형한다. 저장소 전용 helper에 의존하지 않도록
    /// 정규 base64url JSON payload를 시험 코드에서 직접 다룬다.
    /// </summary>
    private static string MutateCursor(string cursor, Action<JsonObject> mutate)
    {
        var bytes = Base64Url.DecodeFromChars(cursor);
        var payload = JsonNode.Parse(bytes)!.AsObject();
        mutate(payload);
        return Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(payload));
    }

    private static void SetUnsupportedVersion(JsonObject payload)
    {
        var key = FindVersionKey(payload);
        Assert.That(key, Is.Not.Null, $"Cursor payload has no version field: {payload.ToJsonString()}");
        var current = payload[key!]!.GetValue<int>();
        payload[key!] = current + 1;
    }

    private static void RemoveSortValue(JsonObject payload)
    {
        var versionKey = FindVersionKey(payload);
        var publicIdKey = FindPublicIdKey(payload);
        var sortKeys = payload
            .Select(pair => pair.Key)
            .Where(key => key != versionKey && key != publicIdKey)
            .ToArray();
        Assert.That(sortKeys, Is.Not.Empty, $"Cursor payload has no sort value field: {payload.ToJsonString()}");
        foreach (var key in sortKeys)
        {
            payload.Remove(key);
        }
    }

    private static void RemovePublicId(JsonObject payload)
    {
        var key = FindPublicIdKey(payload);
        Assert.That(key, Is.Not.Null, $"Cursor payload has no public id field: {payload.ToJsonString()}");
        payload.Remove(key!);
    }

    private static string? FindVersionKey(JsonObject payload) =>
        payload.Select(pair => pair.Key).FirstOrDefault(key => key is "v" or "version")
        ?? payload
            .Where(pair => pair.Value is JsonValue value
                && value.GetValueKind() == JsonValueKind.Number
                && value.TryGetValue<int>(out _))
            .Select(pair => pair.Key)
            .FirstOrDefault();

    private static string? FindPublicIdKey(JsonObject payload) =>
        payload.Select(pair => pair.Key).FirstOrDefault(key => key is "id" or "publicId" or "pid")
        ?? payload
            .Where(pair => pair.Value is JsonValue value
                && value.TryGetValue<string>(out var text)
                && Guid.TryParse(text, out _))
            .Select(pair => pair.Key)
            .FirstOrDefault();
}
