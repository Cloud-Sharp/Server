using Dapper;
using Npgsql;
using NUnit.Framework;
using File = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Files;

internal sealed record FileEntryRow(
    long Id,
    Guid PublicId,
    long SpaceId,
    long MountId,
    long? ParentFolderId,
    string Name,
    string NormalizedName,
    long CreatedByUserId,
    string EntryType,
    string LifecycleStatus,
    long? TrashOperationId,
    long Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? TrashedAt,
    DateTimeOffset? PurgedAt);

internal sealed record FileStorageRow(
    long Id,
    long MountId,
    string StorageProvider,
    string StorageObjectKey,
    long SizeBytes,
    string? MimeType,
    string? Sha256Checksum,
    string ScanStatus,
    DateTimeOffset? MalwareReleasedAt,
    long? LatestMetadataAnalysisId,
    long? LatestThumbnailAnalysisId);

internal sealed record StoredFileRows(FileEntryRow Entry, FileStorageRow Storage);

internal static class FileRepositoryAssertions
{
    private const string EntryColumns = """
        id, public_id, space_id, mount_id, parent_folder_id, name, normalized_name, created_by_user_id,
        entry_type::text AS entry_type, lifecycle_status::text AS lifecycle_status, trash_operation_id,
        version, created_at, updated_at, trashed_at, purged_at
        """;

    private const string StorageColumns = """
        id, mount_id, storage_provider, storage_object_key, size_bytes, mime_type, checksum_sha256,
        scan_status::text AS scan_status, malware_released_at, latest_metadata_analysis_id, latest_thumbnail_analysis_id
        """;

    public static async Task<FileEntryRow> ReadEntryAsync(NpgsqlConnection sql, long id) =>
        ToEntryRow(await sql.QuerySingleAsync(EntrySelect("id = @Id"), new { Id = id }));

    public static async Task<IReadOnlyList<FileEntryRow>> ReadEntriesAsync(NpgsqlConnection sql, IEnumerable<long> ids) =>
        (await sql.QueryAsync(EntrySelect("id = ANY(@Ids) ORDER BY id"), new { Ids = ids.ToArray() }))
        .Select(ToEntryRow)
        .AsList();

    public static async Task<FileStorageRow> ReadStorageAsync(NpgsqlConnection sql, long id) =>
        ToStorageRow(await sql.QuerySingleAsync(
            $"SELECT {StorageColumns} FROM files WHERE id = @Id", new { Id = id }));

    public static async Task<StoredFileRows> ReadRowsAsync(NpgsqlConnection sql, long id) =>
        new(await ReadEntryAsync(sql, id), await ReadStorageAsync(sql, id));

    public static void AssertMatchesRow(File file, StoredFileRows rows)
    {
        Assert.Multiple(() =>
        {
            Assert.That(file.Id, Is.EqualTo(rows.Entry.Id));
            Assert.That(file.PublicId, Is.EqualTo(rows.Entry.PublicId));
            Assert.That(file.SpaceId, Is.EqualTo(rows.Entry.SpaceId));
            Assert.That(file.MountId, Is.EqualTo(rows.Entry.MountId));
            Assert.That(file.ParentFolderId, Is.EqualTo(rows.Entry.ParentFolderId));
            Assert.That(file.CreatedByUserId, Is.EqualTo(rows.Entry.CreatedByUserId));
            Assert.That(file.Name, Is.EqualTo(rows.Entry.Name));
            Assert.That(file.NormalizedName, Is.EqualTo(rows.Entry.NormalizedName));
            Assert.That(FolderRepositoryTestDatabase.ToLabel(file.LifecycleStatus), Is.EqualTo(rows.Entry.LifecycleStatus));
            Assert.That(file.TrashOperationId, Is.EqualTo(rows.Entry.TrashOperationId));
            Assert.That(file.Version, Is.EqualTo(rows.Entry.Version));
            Assert.That(file.CreatedAt, Is.EqualTo(rows.Entry.CreatedAt));
            Assert.That(file.UpdatedAt, Is.EqualTo(rows.Entry.UpdatedAt));
            Assert.That(file.TrashedAt, Is.EqualTo(rows.Entry.TrashedAt));
            Assert.That(file.PurgedAt, Is.EqualTo(rows.Entry.PurgedAt));
            Assert.That(rows.Storage.Id, Is.EqualTo(rows.Entry.Id));
            Assert.That(rows.Storage.MountId, Is.EqualTo(rows.Entry.MountId));
            Assert.That(file.StorageProvider, Is.EqualTo(rows.Storage.StorageProvider));
            Assert.That(file.StorageObjectKey, Is.EqualTo(rows.Storage.StorageObjectKey));
            Assert.That(file.SizeBytes, Is.EqualTo(rows.Storage.SizeBytes));
            Assert.That(file.MimeType, Is.EqualTo(rows.Storage.MimeType));
            Assert.That(file.Sha256Checksum, Is.EqualTo(rows.Storage.Sha256Checksum));
            Assert.That(FolderRepositoryTestDatabase.ToLabel(file.ScanStatus), Is.EqualTo(rows.Storage.ScanStatus));
            Assert.That(file.MalwareReleasedAt, Is.EqualTo(rows.Storage.MalwareReleasedAt));
        });
    }

    public static FileEntryRow ToEntryRow(dynamic row) => new(
        (long)row.id,
        (Guid)row.public_id,
        (long)row.space_id,
        (long)row.mount_id,
        (long?)row.parent_folder_id,
        (string)row.name,
        (string)row.normalized_name,
        (long)row.created_by_user_id,
        (string)row.entry_type,
        (string)row.lifecycle_status,
        (long?)row.trash_operation_id,
        (long)row.version,
        (DateTimeOffset)row.created_at,
        (DateTimeOffset)row.updated_at,
        (DateTimeOffset?)row.trashed_at,
        (DateTimeOffset?)row.purged_at);

    public static FileStorageRow ToStorageRow(dynamic row) => new(
        (long)row.id,
        (long)row.mount_id,
        (string)row.storage_provider,
        (string)row.storage_object_key,
        (long)row.size_bytes,
        (string?)row.mime_type,
        (string?)row.checksum_sha256,
        (string)row.scan_status,
        (DateTimeOffset?)row.malware_released_at,
        (long?)row.latest_metadata_analysis_id,
        (long?)row.latest_thumbnail_analysis_id);

    private static string EntrySelect(string condition) =>
        $"SELECT {EntryColumns} FROM directory_entries WHERE {condition}";
}
