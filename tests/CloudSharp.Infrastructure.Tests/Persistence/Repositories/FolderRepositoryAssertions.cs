using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Folders;
using Dapper;
using FluentResults;
using Npgsql;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories;

/// <summary>directory_entries 행을 저장된 값 그대로 담는다. 스냅샷과 같은 매핑을 다시 쓰지 않고 열 값을 비교한다.</summary>
internal sealed record EntryRow(
    long Id,
    Guid PublicId,
    long SpaceId,
    long MountId,
    long? ParentFolderId,
    string Name,
    string NormalizedName,
    string LifecycleStatus,
    long Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? TrashedAt,
    DateTimeOffset? PurgedAt);

internal static class FolderRepositoryAssertions
{
    private const string EntryColumns = """
        id, public_id, space_id, mount_id, parent_folder_id, name, normalized_name,
        lifecycle_status::text AS lifecycle_status, version, created_at, updated_at, trashed_at, purged_at
        """;

    public static async Task<EntryRow> ReadEntryAsync(NpgsqlConnection sql, long id) =>
        ToEntryRow(await sql.QuerySingleAsync(EntrySelect("id = @Id"), new { Id = id }));

    public static async Task<IReadOnlyList<EntryRow>> ReadEntriesAsync(NpgsqlConnection sql, IEnumerable<long> ids) =>
        (await sql.QueryAsync(EntrySelect("id = ANY(@Ids) ORDER BY id"), new { Ids = ids.ToArray() }))
        .Select(ToEntryRow)
        .AsList();

    /// <summary>저장소의 연결과 현재 트랜잭션으로 읽은 행을 변환해 돌려준다.</summary>
    public static Task<EntryRow?> FindEntryAsync(FolderRepositoryScope scope, long id, CancellationToken cancellationToken = default) =>
        ToEntryRowAsync(scope.Session.Connection.QuerySingleOrDefaultAsync(
            scope.Session.CreateCommand(EntrySelect("id = @Id"), new { Id = id }, cancellationToken: cancellationToken)));

    private static string EntrySelect(string condition) =>
        $"SELECT {EntryColumns} FROM directory_entries WHERE {condition}";

    private static async Task<EntryRow?> ToEntryRowAsync(Task<dynamic?> task) =>
        await task is { } row ? ToEntryRow(row) : null;

    private static EntryRow ToEntryRow(dynamic row) => new(
        (long)row.id,
        (Guid)row.public_id,
        (long)row.space_id,
        (long)row.mount_id,
        (long?)row.parent_folder_id,
        (string)row.name,
        (string)row.normalized_name,
        (string)row.lifecycle_status,
        (long)row.version,
        (DateTimeOffset)row.created_at,
        (DateTimeOffset)row.updated_at,
        (DateTimeOffset?)row.trashed_at,
        (DateTimeOffset?)row.purged_at);

    /// <summary>조회 당시 저장 행의 값과 스냅샷의 식별자·이름·상태·버전·시각이 같은지 확인한다.</summary>
    public static void AssertMatchesRow(Folder folder, EntryRow row)
    {
        Assert.Multiple(() =>
        {
            Assert.That(folder.Id, Is.EqualTo(row.Id));
            Assert.That(folder.PublicId, Is.EqualTo(row.PublicId));
            Assert.That(folder.SpaceId, Is.EqualTo(row.SpaceId));
            Assert.That(folder.MountId, Is.EqualTo(row.MountId));
            Assert.That(folder.ParentFolderId, Is.EqualTo(row.ParentFolderId));
            Assert.That(folder.Name, Is.EqualTo(row.Name));
            Assert.That(folder.NormalizedName, Is.EqualTo(row.NormalizedName));
            Assert.That(FolderRepositoryTestDatabase.ToLabel(folder.Status), Is.EqualTo(row.LifecycleStatus));
            Assert.That(folder.Version, Is.EqualTo(row.Version));
            Assert.That(folder.CreatedAt, Is.EqualTo(row.CreatedAt));
            Assert.That(folder.UpdatedAt, Is.EqualTo(row.UpdatedAt));
            Assert.That(folder.TrashedAt, Is.EqualTo(row.TrashedAt));
            Assert.That(folder.PurgedAt, Is.EqualTo(row.PurgedAt));
        });
    }

    public static void AssertSuccess(ResultBase result) =>
        Assert.That(result.IsSuccess, Is.True, result.ToString());

    public static T RequireSuccess<T>(Result<T> result)
    {
        Assert.That(result.IsSuccess, Is.True, result.ToString());
        return result.Value;
    }

    public static void AssertErrorCode(ResultBase result, string expectedCode) => Assert.Multiple(() =>
    {
        Assert.That(result.IsFailed, Is.True, result.ToString());
        Assert.That(result.Errors.Any(error =>
            error.Metadata.TryGetValue(CloudSharpError.ErrorCodeMetadataKey, out var code)
            && code is string value
            && value == expectedCode), Is.True, $"Expected error code {expectedCode}: {result}");
    });
}
