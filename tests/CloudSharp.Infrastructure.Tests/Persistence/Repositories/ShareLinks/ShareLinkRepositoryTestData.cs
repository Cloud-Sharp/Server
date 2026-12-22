using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.ShareLinks;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Infrastructure.Persistence.DbContext;
using Dapper;
using Npgsql;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.ShareLinks;

internal sealed record SeededShareLink(long Id, Guid PublicId, string TokenHash);

internal sealed record ShareLinkRow(
    long Id,
    Guid PublicId,
    long SpaceId,
    long MountId,
    long CreatedByUserId,
    string TokenHash,
    string? Title,
    string? PasswordHash,
    string TargetType,
    long? FileId,
    long? FolderId,
    string Status,
    bool AllowPreview,
    bool AllowDownload,
    DateTimeOffset? ExpiresAt,
    long? MaxDownloadCount,
    long DownloadAttemptCount,
    long DownloadCompletedCount,
    long Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? LastAccessedAt,
    DateTimeOffset? DisabledAt,
    DateTimeOffset? RevokedAt);

internal sealed record ShareLinkOutboxRow(
    long Id,
    Guid EventId,
    string EventType,
    string? AggregateType,
    long? AggregateId,
    Guid? AggregatePublicId,
    long? SpaceId,
    string PayloadJson,
    DateTimeOffset OccurredAt);

internal sealed record ShareLinkAuditRow(
    long Id,
    Guid EventId,
    Guid? SourceEventId,
    string EventType,
    string ActorType,
    long? ActorUserId,
    Guid? ActorPublicId,
    string? SubjectType,
    Guid? SubjectPublicId,
    long? SpaceId,
    Guid? SpacePublicId,
    string Outcome,
    string? ReasonCode,
    string MetadataJson,
    DateTimeOffset OccurredAt,
    DateTimeOffset CreatedAt);

internal sealed record ShareLinkUserRow(
    long Id,
    Guid PublicId,
    string? DisplayName,
    string? UserName);

internal sealed record SeededAccessState(
    SeededShareLink Link,
    SeededEntry Target,
    SeededEntry Parent,
    SeededEntry Root);

public enum ShareLinkAccessState
{
    Baseline,
    DisabledLink,
    RevokedLink,
    ExpiredLink,
    ActiveWithExpiredTime,
    SpaceArchived,
    SpaceDeleting,
    SpaceDeleted,
    MountArchived,
    TargetTrashed,
    TargetPurged,
    TopAncestorTrashing,
}

/// <summary>
/// Share Link 저장소 계약 테스트가 공유하는 데이터 초기화와 SQL 관찰 도구다. 모든 초기 링크는
/// 매개변수화한 SQL로 저장하고 명시적 ID를 쓴 경우에도 identity 순번을 맞춘다.
/// </summary>
internal sealed class ShareLinkRepositoryTestData(FolderRepositoryTestDatabase database)
{
    public static readonly DateTimeOffset T = FolderRepositoryTestDatabase.CreatedAt;
    public const long OneMicrosecondTicks = 10;

    public static DateTimeOffset AddMicroseconds(DateTimeOffset value, long microseconds) =>
        value.AddTicks(OneMicrosecondTicks * microseconds);

    public async Task ResetAsync()
    {
        await database.ResetAsync();
        await using var sql = await database.OpenConnectionAsync();
        await sql.ExecuteAsync("TRUNCATE TABLE audit_events RESTART IDENTITY");
        await sql.ExecuteAsync("TRUNCATE TABLE share_links RESTART IDENTITY");
        await sql.ExecuteAsync("""
            UPDATE users
            SET display_name = NULL, user_name = NULL, normalized_user_name = NULL,
                status = 'ACTIVE'::user_status_t, suspended_at = NULL, deleted_at = NULL,
                security_version = 1, version = 1, updated_at = @CreatedAt
            WHERE id = ANY(@Ids)
            """, new
        {
            CreatedAt = T,
            Ids = new[] { FolderRepositoryTestDatabase.UserId, FolderRepositoryTestDatabase.OtherUserId },
        });
        database.Logs.Clear();
    }

    public async Task<SeededShareLink> InsertShareLinkAsync(
        SeededEntry target,
        ShareLinkStatus status = ShareLinkStatus.Active,
        string? title = null,
        string? passwordHash = null,
        DateTimeOffset? expiresAt = null,
        bool allowPreview = true,
        bool allowDownload = true,
        long? maxDownloadCount = null,
        long downloadAttemptCount = 0,
        long downloadCompletedCount = 0,
        long version = 1,
        DateTimeOffset? createdAt = null,
        DateTimeOffset? updatedAt = null,
        DateTimeOffset? lastAccessedAt = null,
        DateTimeOffset? disabledAt = null,
        DateTimeOffset? revokedAt = null,
        Guid? publicId = null,
        string? tokenHash = null,
        long? id = null,
        long createdByUserId = FolderRepositoryTestDatabase.UserId,
        NpgsqlConnection? connection = null,
        NpgsqlTransaction? transaction = null)
    {
        var created = createdAt ?? T;
        var updated = updatedAt ?? created;
        if (status == ShareLinkStatus.Disabled && disabledAt is null)
        {
            disabledAt = updated;
        }

        if (status == ShareLinkStatus.Revoked && revokedAt is null)
        {
            revokedAt = updated;
        }

        if (status == ShareLinkStatus.Expired && expiresAt is null)
        {
            if (updated <= created)
            {
                throw new ArgumentException("An expired seed link requires expires_at after created_at.");
            }

            expiresAt = updated;
        }

        var linkPublicId = publicId ?? Guid.CreateVersion7();
        var storedTokenHash = tokenHash ?? (Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"));
        await using var owned = connection is null ? await database.OpenConnectionAsync() : null;
        var sql = connection ?? owned!;
        const string insertSql = """
            INSERT INTO share_links
                (id, public_id, space_id, mount_id, created_by_user_id, token_hash, title, password_hash,
                 target_type, file_id, folder_id, status, allow_preview, allow_download, expires_at,
                 max_download_count, download_attempt_count, download_completed_count, version,
                 created_at, updated_at, last_accessed_at, disabled_at, revoked_at)
            SELECT COALESCE(CAST(@Id AS BIGINT), nextval(pg_get_serial_sequence('share_links', 'id'))),
                   @PublicId, entry.space_id, entry.mount_id, @CreatedByUserId, @TokenHash,
                   @Title, @PasswordHash, entry.entry_type::text::target_type_t,
                   CASE WHEN entry.entry_type = 'FILE' THEN entry.id END,
                   CASE WHEN entry.entry_type = 'FOLDER' THEN entry.id END,
                   @Status::share_link_status_t, @AllowPreview, @AllowDownload, @ExpiresAt,
                   @MaxDownloadCount, @DownloadAttemptCount, @DownloadCompletedCount, @Version,
                   @CreatedAt, @UpdatedAt, @LastAccessedAt, @DisabledAt, @RevokedAt
            FROM directory_entries AS entry
            WHERE entry.id = @TargetId
            RETURNING id, public_id, token_hash;
            """;
        object inserted = await sql.QuerySingleAsync(insertSql, new
        {
            Id = id,
            PublicId = linkPublicId,
            CreatedByUserId = createdByUserId,
            TokenHash = storedTokenHash,
            Title = title,
            PasswordHash = passwordHash,
            Status = Label(status),
            AllowPreview = allowPreview,
            AllowDownload = allowDownload,
            ExpiresAt = expiresAt,
            MaxDownloadCount = maxDownloadCount,
            DownloadAttemptCount = downloadAttemptCount,
            DownloadCompletedCount = downloadCompletedCount,
            Version = version,
            CreatedAt = created,
            UpdatedAt = updated,
            LastAccessedAt = lastAccessedAt,
            DisabledAt = disabledAt,
            RevokedAt = revokedAt,
            TargetId = target.Id,
        }, transaction);
        dynamic row = inserted;
        var seeded = new SeededShareLink((long)row.id, (Guid)row.public_id, (string)row.token_hash);
        await sql.ExecuteAsync("""
            SELECT setval(pg_get_serial_sequence('share_links', 'id'),
                          (SELECT MAX(id) FROM share_links), true);
            """, transaction: transaction);
        return seeded;
    }

    public async Task<SeededAccessState> SeedAccessStateAsync(ShareLinkAccessState state)
    {
        if (state == ShareLinkAccessState.Baseline)
        {
            throw new ArgumentOutOfRangeException(nameof(state), "Baseline has its own fixture data.");
        }

        var createdAt = T.AddHours(-1);
        var updatedAt = T.AddMinutes(-30);
        var targetStatus = state switch
        {
            ShareLinkAccessState.TargetTrashed => ContentLifecycleStatus.Trashed,
            ShareLinkAccessState.TargetPurged => ContentLifecycleStatus.Purged,
            _ => ContentLifecycleStatus.Active,
        };
        var root = await database.InsertFolderAsync(
            database.MountId, null, "Variant root", createdAt: createdAt, updatedAt: updatedAt);
        var parent = await database.InsertFolderAsync(
            database.MountId, root.Id, "Variant parent", createdAt: createdAt, updatedAt: updatedAt);
        var target = await database.InsertFileAsync(
            database.MountId,
            parent.Id,
            "variant-file.bin",
            status: targetStatus,
            createdAt: createdAt,
            updatedAt: state == ShareLinkAccessState.TargetPurged ? T.AddHours(1) : updatedAt,
            trashedAt: state is ShareLinkAccessState.TargetTrashed or ShareLinkAccessState.TargetPurged
                ? T.AddMinutes(-40)
                : null,
            purgedAt: state == ShareLinkAccessState.TargetPurged ? T.AddHours(1) : null);

        switch (state)
        {
            case ShareLinkAccessState.SpaceArchived:
                await SetSpaceStatusAsync(FolderRepositoryTestDatabase.SpaceId, SpaceStatus.Archived);
                break;
            case ShareLinkAccessState.SpaceDeleting:
                await SetSpaceStatusAsync(FolderRepositoryTestDatabase.SpaceId, SpaceStatus.Deleting);
                break;
            case ShareLinkAccessState.SpaceDeleted:
                await SetSpaceStatusAsync(FolderRepositoryTestDatabase.SpaceId, SpaceStatus.Deleted);
                break;
            case ShareLinkAccessState.MountArchived:
                await SetMountStatusAsync(database.MountId, MountStatus.Archived);
                break;
            case ShareLinkAccessState.TopAncestorTrashing:
                await SetEntryStatusAsync(root.Id, ContentLifecycleStatus.Trashing);
                break;
        }

        SeededShareLink link;
        switch (state)
        {
            case ShareLinkAccessState.DisabledLink:
                link = await InsertShareLinkAsync(
                    target, ShareLinkStatus.Disabled, createdAt: createdAt, updatedAt: updatedAt,
                    disabledAt: createdAt);
                break;
            case ShareLinkAccessState.RevokedLink:
                link = await InsertShareLinkAsync(
                    target, ShareLinkStatus.Revoked, createdAt: createdAt, updatedAt: updatedAt,
                    revokedAt: createdAt);
                break;
            case ShareLinkAccessState.ExpiredLink:
                link = await InsertShareLinkAsync(
                    target, ShareLinkStatus.Expired, createdAt: createdAt, updatedAt: T,
                    expiresAt: T.AddMinutes(-30));
                break;
            case ShareLinkAccessState.ActiveWithExpiredTime:
                link = await InsertShareLinkAsync(
                    target, ShareLinkStatus.Active, createdAt: createdAt, updatedAt: updatedAt,
                    expiresAt: T.AddMinutes(-30));
                break;
            default:
                link = await InsertShareLinkAsync(
                    target, ShareLinkStatus.Active, createdAt: createdAt, updatedAt: updatedAt);
                break;
        }

        return new SeededAccessState(link, target, parent, root);
    }

    public async Task SetSpaceStatusAsync(long spaceId, SpaceStatus status, DateTimeOffset? at = null)
    {
        var time = at ?? T;
        await using var sql = await database.OpenConnectionAsync();
        await sql.ExecuteAsync("""
            UPDATE spaces
            SET status = @Status::space_status_t,
                archived_at = @ArchivedAt,
                deleting_at = @DeletingAt,
                deleted_at = @DeletedAt,
                version = version + 1,
                updated_at = @UpdatedAt
            WHERE id = @SpaceId;
            """, new
        {
            SpaceId = spaceId,
            Status = Label(status),
            ArchivedAt = status == SpaceStatus.Archived ? time : (DateTimeOffset?)null,
            DeletingAt = status is SpaceStatus.Deleting or SpaceStatus.Deleted ? time : (DateTimeOffset?)null,
            DeletedAt = status == SpaceStatus.Deleted ? time : (DateTimeOffset?)null,
            UpdatedAt = time,
        });
    }

    public async Task SetMountStatusAsync(long mountId, MountStatus status, DateTimeOffset? at = null)
    {
        var time = at ?? T;
        await using var sql = await database.OpenConnectionAsync();
        await sql.ExecuteAsync("""
            UPDATE mounts
            SET status = @Status::mount_status_t,
                archived_at = @ArchivedAt,
                version = version + 1,
                updated_at = @UpdatedAt
            WHERE id = @MountId;
            """, new
        {
            MountId = mountId,
            Status = Label(status),
            ArchivedAt = status == MountStatus.Archived ? time : (DateTimeOffset?)null,
            UpdatedAt = time,
        });
    }

    public async Task SetEntryStatusAsync(
        long entryId, ContentLifecycleStatus status, DateTimeOffset? at = null)
    {
        var time = at ?? T;
        await using var sql = await database.OpenConnectionAsync();
        await sql.ExecuteAsync("""
            UPDATE directory_entries
            SET lifecycle_status = @Status::content_lifecycle_status_t,
                version = version + 1,
                updated_at = @UpdatedAt
            WHERE id = @Id;
            """, new
        {
            Id = entryId,
            Status = FolderRepositoryTestDatabase.ToLabel(status),
            UpdatedAt = time,
        });
    }

    public async Task SetUserProfileAsync(long userId, string? displayName, string? userName = null,
        DateTimeOffset? at = null)
    {
        await using var sql = await database.OpenConnectionAsync();
        await sql.ExecuteAsync("""
            UPDATE users
            SET display_name = @DisplayName,
                user_name = @UserName,
                normalized_user_name = @NormalizedUserName,
                version = version + 1,
                updated_at = @UpdatedAt
            WHERE id = @UserId;
            """, new
        {
            UserId = userId,
            DisplayName = displayName,
            UserName = userName,
            NormalizedUserName = userName?.ToUpperInvariant(),
            UpdatedAt = at ?? T,
        });
    }

    public async Task<ShareLinkRow> ReadShareLinkAsync(long id)
    {
        await using var sql = await database.OpenConnectionAsync();
        return await ReadShareLinkAsync(sql, id);
    }

    public async Task<ShareLinkRow> ReadShareLinkAsync(NpgsqlConnection sql, long id) =>
        await FindShareLinkAsync(sql, id)
        ?? throw new InvalidOperationException($"Share link {id} was not found.");

    public async Task<ShareLinkRow?> FindShareLinkAsync(NpgsqlConnection sql, long id)
    {
        object? row = await sql.QuerySingleOrDefaultAsync(
            $"SELECT {ShareLinkColumns} FROM share_links WHERE id = @Id", new { Id = id });
        return row is null ? null : ToShareLinkRow(row);
    }

    public async Task<IReadOnlyList<ShareLinkRow>> ReadShareLinksAsync(NpgsqlConnection sql, IEnumerable<long>? ids = null)
    {
        var rows = ids is null
            ? await sql.QueryAsync($"SELECT {ShareLinkColumns} FROM share_links ORDER BY id")
            : await sql.QueryAsync(
                $"SELECT {ShareLinkColumns} FROM share_links WHERE id = ANY(@Ids) ORDER BY id",
                new { Ids = ids.ToArray() });
        return rows.Select(row => ToShareLinkRow((object)row)).AsList();
    }

    public async Task<IReadOnlyList<ShareLinkRow>> ReadShareLinksAsync()
    {
        await using var sql = await database.OpenConnectionAsync();
        return await ReadShareLinksAsync(sql);
    }

    public async Task<ShareLinkUserRow> ReadUserAsync(NpgsqlConnection sql, long id)
    {
        object row = await sql.QuerySingleAsync("""
            SELECT id, public_id, display_name, user_name
            FROM users
            WHERE id = @Id;
            """, new { Id = id });
        dynamic value = row;
        return new ShareLinkUserRow(
            (long)value.id,
            (Guid)value.public_id,
            (string?)value.display_name,
            (string?)value.user_name);
    }

    public async Task<(Guid SpacePublicId, Guid MountPublicId)> ReadLocationAsync(
        NpgsqlConnection sql, long mountId)
    {
        object row = await sql.QuerySingleAsync("""
            SELECT space.public_id AS space_public_id, mount.public_id AS mount_public_id
            FROM mounts AS mount
            JOIN spaces AS space ON space.id = mount.space_id
            WHERE mount.id = @MountId;
            """, new { MountId = mountId });
        dynamic value = row;
        return ((Guid)value.space_public_id, (Guid)value.mount_public_id);
    }

    public async Task<IReadOnlyList<ShareLinkOutboxRow>> ReadOutboxAsync(NpgsqlConnection sql)
    {
        var rows = await sql.QueryAsync("""
            SELECT id, event_id, event_type, aggregate_type, aggregate_id, aggregate_public_id, space_id,
                   payload_json::text AS payload_json, occurred_at
            FROM outbox_events
            ORDER BY id;
            """);
        return rows.Select(row =>
        {
            dynamic value = (object)row;
            return new ShareLinkOutboxRow(
                (long)value.id,
                (Guid)value.event_id,
                (string)value.event_type,
                (string?)value.aggregate_type,
                (long?)value.aggregate_id,
                (Guid?)value.aggregate_public_id,
                (long?)value.space_id,
                (string)value.payload_json,
                (DateTimeOffset)value.occurred_at);
        }).AsList();
    }

    public async Task<IReadOnlyList<ShareLinkAuditRow>> ReadAuditAsync(NpgsqlConnection sql)
    {
        var rows = await sql.QueryAsync("""
            SELECT id, event_id, source_event_id, event_type, actor_type::text AS actor_type,
                   actor_user_id, actor_public_id, subject_type, subject_public_id,
                   space_id, space_public_id, outcome::text AS outcome, reason_code,
                   metadata_json::text AS metadata_json, occurred_at, created_at
            FROM audit_events
            ORDER BY id;
            """);
        return rows.Select(row =>
        {
            dynamic value = (object)row;
            return new ShareLinkAuditRow(
                (long)value.id,
                (Guid)value.event_id,
                (Guid?)value.source_event_id,
                (string)value.event_type,
                (string)value.actor_type,
                (long?)value.actor_user_id,
                (Guid?)value.actor_public_id,
                (string?)value.subject_type,
                (Guid?)value.subject_public_id,
                (long?)value.space_id,
                (Guid?)value.space_public_id,
                (string)value.outcome,
                (string?)value.reason_code,
                (string)value.metadata_json,
                (DateTimeOffset)value.occurred_at,
                (DateTimeOffset)value.created_at);
        }).AsList();
    }

    public async Task<long> CountRowsAsync(NpgsqlConnection sql, string table) =>
        await sql.ExecuteScalarAsync<long>($"SELECT COUNT(*)::bigint FROM {table}");

    internal static string Label(Enum value) =>
        new PostgresEnumNameTranslator().TranslateMemberName(value.ToString());

    private static ShareLinkRow ToShareLinkRow(object raw)
    {
        dynamic row = raw;
        return new ShareLinkRow(
            (long)row.id,
            (Guid)row.public_id,
            (long)row.space_id,
            (long)row.mount_id,
            (long)row.created_by_user_id,
            (string)row.token_hash,
            (string?)row.title,
            (string?)row.password_hash,
            (string)row.target_type,
            (long?)row.file_id,
            (long?)row.folder_id,
            (string)row.status,
            (bool)row.allow_preview,
            (bool)row.allow_download,
            (DateTimeOffset?)row.expires_at,
            (long?)row.max_download_count,
            (long)row.download_attempt_count,
            (long)row.download_completed_count,
            (long)row.version,
            (DateTimeOffset)row.created_at,
            (DateTimeOffset)row.updated_at,
            (DateTimeOffset?)row.last_accessed_at,
            (DateTimeOffset?)row.disabled_at,
            (DateTimeOffset?)row.revoked_at);
    }

    private const string ShareLinkColumns = """
        id, public_id, space_id, mount_id, created_by_user_id, token_hash, title, password_hash,
        target_type::text AS target_type, file_id, folder_id, status::text AS status,
        allow_preview, allow_download, expires_at, max_download_count, download_attempt_count,
        download_completed_count, version, created_at, updated_at, last_accessed_at,
        disabled_at, revoked_at
        """;
}
