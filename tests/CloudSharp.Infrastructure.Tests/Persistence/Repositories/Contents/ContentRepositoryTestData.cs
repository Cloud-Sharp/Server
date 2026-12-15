using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.UseCases.Contents;
using CloudSharp.Core.UseCases.Contents.Listings;
using CloudSharp.Core.UseCases.Contents.Searches;
using Dapper;
using Npgsql;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Contents;

/// <summary>저장된 files 행에서 목록·검색 snapshot이 담는 값만 읽는다.</summary>
internal sealed record FileContentRow(
    long Id,
    long MountId,
    long SizeBytes,
    string? MimeType,
    string ScanStatus,
    DateTimeOffset? MalwareReleasedAt);

/// <summary>
/// Content 저장소 계약 테스트가 공유하는 시드·관찰 도우미다. 결정적인 PublicId와 마이크로초 시각을 쓴다.
/// </summary>
internal static class ContentRepositoryTestData
{
    /// <summary>비교 가능한 UUIDv7 형태의 결정적 PublicId다. 뒤 6바이트 순서로 정렬된다.</summary>
    public static Guid PublicId(int ordinal) =>
        Guid.Parse($"00000000-0000-7000-8000-{ordinal:D12}");

    /// <summary>1마이크로초를 나타내는 tick 수다.</summary>
    public const long OneMicrosecond = 10;

    public static DateTimeOffset Microsecond(this DateTimeOffset value, int microseconds) =>
        value.AddTicks(OneMicrosecond * microseconds);

    public static async Task<long> InsertMountAsync(
        FolderRepositoryTestDatabase database,
        long spaceId,
        string name)
    {
        await using var sql = await database.OpenConnectionAsync();
        return await sql.QuerySingleAsync<long>("""
            INSERT INTO mounts (public_id, space_id, name, visibility, created_at, updated_at)
            VALUES (@PublicId, @SpaceId, @Name, 'PRIVATE', @CreatedAt, @CreatedAt)
            RETURNING id;
            """, new
        {
            PublicId = Guid.CreateVersion7(),
            SpaceId = spaceId,
            Name = name,
            CreatedAt = FolderRepositoryTestDatabase.CreatedAt,
        });
    }

    public static async Task UpdateMountStatusAsync(
        FolderRepositoryTestDatabase database,
        long mountId,
        string statusLabel,
        DateTimeOffset? archivedAt = null)
    {
        await using var sql = await database.OpenConnectionAsync();
        await sql.ExecuteAsync("""
            UPDATE mounts
            SET status = @Status::mount_status_t, archived_at = @ArchivedAt, updated_at = @UpdatedAt
            WHERE id = @MountId;
            """, new
        {
            MountId = mountId,
            Status = statusLabel,
            ArchivedAt = archivedAt,
            UpdatedAt = FolderRepositoryTestDatabase.UpdatedAt,
        });
    }

    public static async Task<FileContentRow> ReadFileContentRowAsync(
        FolderRepositoryTestDatabase database,
        long fileId)
    {
        await using var sql = await database.OpenConnectionAsync();
        return await ReadFileContentRowAsync(sql, fileId);
    }

    public static async Task<FileContentRow> ReadFileContentRowAsync(NpgsqlConnection sql, long fileId)
    {
        var row = await sql.QuerySingleAsync("""
            SELECT id AS "Id", mount_id AS "MountId", size_bytes AS "SizeBytes", mime_type AS "MimeType",
                   scan_status::text AS "ScanStatus", malware_released_at AS "MalwareReleasedAt"
            FROM files
            WHERE id = @FileId;
            """, new { FileId = fileId });
        return new FileContentRow(
            (long)row.Id,
            (long)row.MountId,
            (long)row.SizeBytes,
            (string?)row.MimeType,
            (string)row.ScanStatus,
            (DateTimeOffset?)row.MalwareReleasedAt);
    }

    /// <summary>Core가 만드는 것과 같은 정규화·분리로 검색 조건을 직접 만든다. ToReadCriteria는 다른 어셈블리 internal이다.</summary>
    public static ContentSearchReadCriteria Criteria(
        string? text = null,
        IEnumerable<Guid>? tagPublicIds = null,
        ContentEntryTypeFilter type = ContentEntryTypeFilter.All,
        ContentLifecycleStatus lifecycleStatus = ContentLifecycleStatus.Active,
        ContentSearchSort sort = ContentSearchSort.UpdatedAt,
        bool descending = true)
    {
        var normalized = text?.Trim().ToUpperInvariant();
        var terms = normalized is null
            ? Array.Empty<string>()
            : normalized.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return new ContentSearchReadCriteria(
            normalized,
            terms,
            tagPublicIds?.Distinct().ToArray() ?? Array.Empty<Guid>(),
            type,
            lifecycleStatus,
            sort,
            descending);
    }

    /// <summary>RP-45-DB-04의 여섯 항목이다. 내부 ID는 각 그룹에서 PublicId의 역순이 되도록 저장한다.</summary>
    internal sealed record SixEntryScenario(
        SeededEntry D1,
        SeededEntry D2,
        SeededEntry F1,
        SeededEntry F2,
        SeededEntry F3,
        SeededEntry F4);

    public static async Task<SixEntryScenario> SeedSixEntriesAsync(
        FolderRepositoryTestDatabase database,
        long mountId,
        long? parentFolderId)
    {
        var t = FolderRepositoryTestDatabase.CreatedAt.AddHours(1);
        // 폴더 그룹: PublicId D2 < D1, 내부 ID는 D1 < D2가 되도록 D1을 먼저 저장한다.
        var d1 = await database.InsertFolderAsync(
            mountId, parentFolderId, "alphaDoc", publicId: PublicId(2), updatedAt: t);
        var d2 = await database.InsertFolderAsync(
            mountId, parentFolderId, "ZuluDoc", publicId: PublicId(1), updatedAt: t);
        // 파일 그룹: PublicId F4 < F3 < F2 < F1, 내부 ID는 F1 < F2 < F3 < F4.
        var f1 = await database.InsertFileAsync(
            mountId, parentFolderId, "ableDoc", sizeBytes: 0, publicId: PublicId(6), updatedAt: t);
        var f2 = await database.InsertFileAsync(
            mountId, parentFolderId, "BirdDoc", sizeBytes: 9, publicId: PublicId(5), updatedAt: t.Microsecond(1));
        var f3 = await database.InsertFileAsync(
            mountId, parentFolderId, "cedarDoc", sizeBytes: 9, publicId: PublicId(4), updatedAt: t.Microsecond(-1));
        var f4 = await database.InsertFileAsync(
            mountId, parentFolderId, "DoveDoc", sizeBytes: 4294967296, publicId: PublicId(3), updatedAt: t);
        return new SixEntryScenario(d1, d2, f1, f2, f3, f4);
    }

    /// <summary>RP-45-DB-04가 정한 유형별·방향별 순서를 그대로 돌려준다.</summary>
    public static IReadOnlyList<SeededEntry> ExpectedSixEntryOrder(
        SixEntryScenario scenario,
        ContentChildrenSort sort,
        bool descending,
        ContentEntryTypeFilter type)
    {
        SeededEntry[] all = (sort, descending) switch
        {
            (ContentChildrenSort.Name, false) => [scenario.D1, scenario.D2, scenario.F1, scenario.F2, scenario.F3, scenario.F4],
            (ContentChildrenSort.Name, true) => [scenario.D2, scenario.D1, scenario.F4, scenario.F3, scenario.F2, scenario.F1],
            (ContentChildrenSort.Size, false) => [scenario.D1, scenario.D2, scenario.F1, scenario.F3, scenario.F2, scenario.F4],
            (ContentChildrenSort.Size, true) => [scenario.D2, scenario.D1, scenario.F4, scenario.F2, scenario.F3, scenario.F1],
            (ContentChildrenSort.UpdatedAt, false) => [scenario.D2, scenario.D1, scenario.F3, scenario.F4, scenario.F1, scenario.F2],
            (ContentChildrenSort.UpdatedAt, true) => [scenario.D1, scenario.D2, scenario.F2, scenario.F1, scenario.F4, scenario.F3],
            _ => throw new ArgumentOutOfRangeException(nameof(sort), sort, null),
        };
        var folders = new[] { scenario.D1.Id, scenario.D2.Id };
        return type switch
        {
            ContentEntryTypeFilter.Folder => all.Where(entry => folders.Contains(entry.Id)).ToArray(),
            ContentEntryTypeFilter.File => all.Where(entry => !folders.Contains(entry.Id)).ToArray(),
            _ => all,
        };
    }

    public static ContentEntryReadSnapshot SingleByName(
        ContentEntryReadPage page,
        string name) =>
        page.Items.Single(item => item.Name == name);

    public static void AssertSnapshotMatchesEntryRow(
        ContentEntryReadSnapshot snapshot,
        EntryRow row,
        Guid? expectedParentPublicId)
    {
        Assert.Multiple(() =>
        {
            Assert.That(snapshot.Id, Is.EqualTo(row.Id));
            Assert.That(snapshot.MountId, Is.EqualTo(row.MountId));
            Assert.That(snapshot.PublicId, Is.EqualTo(row.PublicId));
            Assert.That(snapshot.Name, Is.EqualTo(row.Name));
            Assert.That(
                FolderRepositoryTestDatabase.ToLabel(snapshot.LifecycleStatus),
                Is.EqualTo(row.LifecycleStatus));
            Assert.That(snapshot.UpdatedAt, Is.EqualTo(row.UpdatedAt));
            Assert.That(snapshot.ParentFolderPublicId, Is.EqualTo(expectedParentPublicId));
        });
    }

    public static void AssertFileSnapshotMatchesFileRow(FileEntryReadSnapshot snapshot, FileContentRow row)
    {
        Assert.Multiple(() =>
        {
            Assert.That(snapshot.SizeBytes, Is.EqualTo(row.SizeBytes));
            Assert.That(snapshot.MimeType, Is.EqualTo(row.MimeType));
            Assert.That(
                FolderRepositoryTestDatabase.ToLabel(snapshot.ScanStatus),
                Is.EqualTo(row.ScanStatus));
            Assert.That(snapshot.MalwareReleasedAt, Is.EqualTo(row.MalwareReleasedAt));
        });
    }
}
