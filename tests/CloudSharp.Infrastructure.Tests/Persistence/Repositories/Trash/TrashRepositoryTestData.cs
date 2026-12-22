using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.Domain.Tags;
using CloudSharp.Core.Domain.TrashOperations;
using CloudSharp.Infrastructure.Persistence.DbContext;
using Dapper;
using Npgsql;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Trash;

internal sealed record SeededOperation(long Id, Guid PublicId);

internal sealed record SeededSpace(long Id, Guid PublicId);

internal sealed record SeededMount(long Id, Guid PublicId, long SpaceId);

internal sealed record SeededTagRef(long Id, Guid PublicId);

internal sealed record SeededShareLink(long Id, Guid PublicId);

internal sealed record SeededOutbox(long Id, Guid EventId);

internal sealed record SeededAudit(long Id, Guid EventId);

internal sealed record TrashOperationRow(
    long Id,
    Guid PublicId,
    long SpaceId,
    long MountId,
    long? RequestedByUserId,
    string OperationType,
    string TargetType,
    long? FileId,
    long? FolderId,
    string Status,
    string? Cursor,
    long ProcessedCount,
    int Attempt,
    string? WorkerId,
    DateTimeOffset? LeaseExpiresAt,
    string? LastErrorCode,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt,
    Guid SpacePublicId,
    Guid MountPublicId,
    Guid? RequesterPublicId,
    Guid TargetPublicId);

internal sealed record AuditEventRow(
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

/// <summary>휴지통 저장소 계약 테스트가 쓰는 작업 행과 항목의 작업 참조다. 작업의 앞뒤는 넣은 순서(id)로 정해진다.</summary>
internal sealed class TrashRepositoryTestData(FolderRepositoryTestDatabase database)
{
    private const string OperationSelect = """
        SELECT o.id, o.public_id, o.space_id, o.mount_id, o.requested_by_user_id,
               o.operation_type::text AS operation_type, o.target_type::text AS target_type,
               o.file_id, o.folder_id, o.status::text AS status, o.cursor_json #>> '{}' AS cursor,
               o.processed_count, o.attempt, o.worker_id, o.lease_expires_at, o.last_error_code,
               o.created_at, o.updated_at, o.started_at, o.completed_at,
               s.public_id AS space_public_id, m.public_id AS mount_public_id,
               u.public_id AS requester_public_id, entry.public_id AS target_public_id
        FROM trash_operations AS o
        JOIN spaces AS s ON s.id = o.space_id
        JOIN mounts AS m ON m.id = o.mount_id
        JOIN directory_entries AS entry ON entry.id = COALESCE(o.file_id, o.folder_id)
        LEFT JOIN users AS u ON u.id = o.requested_by_user_id
        """;

    private const string AuditSelect = """
        SELECT id, event_id, source_event_id, event_type, actor_type::text AS actor_type,
               actor_user_id, actor_public_id, subject_type, subject_public_id,
               space_id, space_public_id, outcome::text AS outcome, reason_code,
               metadata_json::text AS metadata_json, occurred_at, created_at
        FROM audit_events
        """;

    public async Task<SeededOperation> InsertOperationAsync(
        TrashOperationType type,
        SeededEntry target,
        TrashOperationStatus status = TrashOperationStatus.Pending,
        long? requestedByUserId = FolderRepositoryTestDatabase.UserId,
        string? cursorJson = null,
        Guid? publicId = null,
        int? attempt = null,
        long? processedCount = null,
        string? workerId = null,
        DateTimeOffset? leaseExpiresAt = null,
        string? lastErrorCode = null,
        DateTimeOffset? createdAt = null,
        DateTimeOffset? updatedAt = null,
        DateTimeOffset? startedAt = null,
        DateTimeOffset? completedAt = null,
        long? totalCount = null)
    {
        var started = status is not TrashOperationStatus.Pending;
        var created = createdAt ?? FolderRepositoryTestDatabase.TrashedAt;
        var updated = updatedAt ?? completedAt ?? FolderRepositoryTestDatabase.UpdatedAt;
        var operationPublicId = publicId ?? Guid.CreateVersion7();
        await using var sql = await database.OpenConnectionAsync();
        var id = await sql.QuerySingleAsync<long>("""
            INSERT INTO trash_operations
                (public_id, space_id, mount_id, requested_by_user_id, operation_type, target_type, file_id, folder_id,
                 status, attempt, total_count, processed_count, worker_id, lease_expires_at, last_error_code,
                 cursor_json, created_at, updated_at, started_at, completed_at)
            SELECT @publicId, entry.space_id, entry.mount_id, @requestedByUserId, @type::trash_operation_type_t,
                   entry.entry_type::text::target_type_t,
                   CASE WHEN entry.entry_type = 'FILE' THEN entry.id END,
                   CASE WHEN entry.entry_type = 'FOLDER' THEN entry.id END,
                   @status::trash_operation_status_t, @attempt, @totalCount, @processedCount, @worker, @lease,
                   @error, @cursorJson::jsonb, @created, @updated, @startedAt, @completedAt
            FROM directory_entries AS entry WHERE entry.id = @entryId
            RETURNING id
            """, new
        {
            publicId = operationPublicId,
            requestedByUserId,
            cursorJson,
            entryId = target.Id,
            type = Label(type),
            status = Label(status),
            attempt = attempt ?? (started ? 1 : 0),
            totalCount,
            processedCount = processedCount ?? 0,
            worker = workerId ?? (status == TrashOperationStatus.Processing ? "trash-worker" : null),
            lease = leaseExpiresAt ?? (status == TrashOperationStatus.Processing
                ? updated.AddMinutes(1) : (DateTimeOffset?)null),
            error = lastErrorCode ?? (status == TrashOperationStatus.Failed ? "TRASH_STORAGE_DELETE_FAILED" : null),
            created,
            updated,
            startedAt = started ? startedAt ?? updated : startedAt,
            completedAt = status is TrashOperationStatus.Completed or TrashOperationStatus.Failed
                ? completedAt ?? updated : completedAt,
        });
        return new SeededOperation(id, operationPublicId);
    }

    /// <summary>항목을 지정한 수명 주기로 바꾸고 작업 참조를 붙인다. 상태에 필요한 시각도 함께 채운다.</summary>
    public Task SetStateAsync(
        ContentLifecycleStatus status, SeededOperation operation, params SeededEntry[] entries) =>
        SetStatesAsync(status, operation, entries);

    public async Task SetStatesAsync(
        ContentLifecycleStatus status,
        SeededOperation? operation,
        IEnumerable<SeededEntry> entries,
        DateTimeOffset? trashedAt = null,
        DateTimeOffset? purgedAt = null,
        long? version = null)
    {
        await using var sql = await database.OpenConnectionAsync();
        await sql.ExecuteAsync("""
            UPDATE directory_entries
            SET lifecycle_status = @status::content_lifecycle_status_t, trash_operation_id = @operationId,
                trashed_at = @trashedAt, purged_at = @purgedAt,
                version = COALESCE(CAST(@version AS BIGINT), version)
            WHERE id = ANY(@ids)
            """, new
        {
            status = FolderRepositoryTestDatabase.ToLabel(status),
            operationId = operation?.Id,
            trashedAt = FolderRepositoryTestDatabase.RequiresTrashedAt(status)
                ? trashedAt ?? FolderRepositoryTestDatabase.TrashedAt : (DateTimeOffset?)null,
            purgedAt = status == ContentLifecycleStatus.Purged
                ? purgedAt ?? FolderRepositoryTestDatabase.PurgedAt : (DateTimeOffset?)null,
            version,
            ids = entries.Select(entry => entry.Id).ToArray(),
        });
    }

    public async Task<SeededSpace> InsertSpaceAsync(
        SpaceStatus status,
        DateTimeOffset? at = null,
        long ownerUserId = FolderRepositoryTestDatabase.UserId)
    {
        var time = at ?? FolderRepositoryTestDatabase.CreatedAt;
        var publicId = Guid.CreateVersion7();
        await using var sql = await database.OpenConnectionAsync();
        var id = await sql.QuerySingleAsync<long>("""
            INSERT INTO spaces
                (public_id, owner_user_id, name, status, created_at, updated_at, archived_at, deleting_at, deleted_at)
            VALUES (@PublicId, @OwnerUserId, @Name, @Status::space_status_t, @Time, @Time,
                    @ArchivedAt, @DeletingAt, @DeletedAt)
            RETURNING id
            """, new
        {
            PublicId = publicId,
            OwnerUserId = ownerUserId,
            Name = $"Trash test space {publicId:N}",
            Status = Label(status),
            Time = time,
            ArchivedAt = status == SpaceStatus.Archived ? time : (DateTimeOffset?)null,
            DeletingAt = status is SpaceStatus.Deleting or SpaceStatus.Deleted ? time : (DateTimeOffset?)null,
            DeletedAt = status == SpaceStatus.Deleted ? time : (DateTimeOffset?)null,
        });
        return new SeededSpace(id, publicId);
    }

    public async Task<SeededMount> InsertMountAsync(
        long spaceId,
        string name = "Trash test mount",
        MountStatus status = MountStatus.Active,
        DateTimeOffset? at = null)
    {
        var time = at ?? FolderRepositoryTestDatabase.CreatedAt;
        var publicId = Guid.CreateVersion7();
        await using var sql = await database.OpenConnectionAsync();
        var id = await sql.QuerySingleAsync<long>("""
            INSERT INTO mounts (public_id, space_id, name, visibility, status, created_at, updated_at, archived_at)
            VALUES (@PublicId, @SpaceId, @Name, 'PRIVATE', @Status::mount_status_t, @Time, @Time, @ArchivedAt)
            RETURNING id
            """, new
        {
            PublicId = publicId,
            SpaceId = spaceId,
            Name = name,
            Status = Label(status),
            Time = time,
            ArchivedAt = status == MountStatus.Archived ? time : (DateTimeOffset?)null,
        });
        return new SeededMount(id, publicId, spaceId);
    }

    public async Task SetMountStatusAsync(long mountId, MountStatus status, DateTimeOffset? at = null)
    {
        var time = at ?? FolderRepositoryTestDatabase.UpdatedAt;
        await using var sql = await database.OpenConnectionAsync();
        await sql.ExecuteAsync("""
            UPDATE mounts
            SET status = @Status::mount_status_t, archived_at = @ArchivedAt, updated_at = @UpdatedAt
            WHERE id = @MountId
            """, new
        {
            MountId = mountId,
            Status = Label(status),
            ArchivedAt = status == MountStatus.Archived ? time : (DateTimeOffset?)null,
            UpdatedAt = time,
        });
    }

    public async Task<SeededTagRef> InsertTagAsync(
        long spaceId,
        string name,
        string? normalizedName = null,
        string color = "#123ABC",
        TagStatus status = TagStatus.Active,
        DateTimeOffset? createdAt = null,
        DateTimeOffset? updatedAt = null,
        DateTimeOffset? deletedAt = null)
    {
        var created = createdAt ?? FolderRepositoryTestDatabase.CreatedAt;
        var updated = updatedAt ?? created;
        var publicId = Guid.CreateVersion7();
        await using var sql = await database.OpenConnectionAsync();
        var id = await sql.QuerySingleAsync<long>("""
            INSERT INTO tags
                (public_id, space_id, name, normalized_name, color, status, created_by_user_id, version,
                 created_at, updated_at, deleted_at)
            VALUES (@PublicId, @SpaceId, @Name, @NormalizedName, @Color, @Status::tag_status_t,
                    @UserId, 1, @CreatedAt, @UpdatedAt, @DeletedAt)
            RETURNING id
            """, new
        {
            PublicId = publicId,
            SpaceId = spaceId,
            Name = name,
            NormalizedName = normalizedName ?? name.ToUpperInvariant(),
            Color = color,
            Status = Label(status),
            UserId = FolderRepositoryTestDatabase.UserId,
            CreatedAt = created,
            UpdatedAt = updated,
            DeletedAt = status == TagStatus.Deleted ? deletedAt ?? updated : deletedAt,
        });
        return new SeededTagRef(id, publicId);
    }

    public async Task<long> InsertFileTagAsync(
        long fileId,
        long tagId,
        DateTimeOffset? createdAt = null,
        DateTimeOffset? deletedAt = null)
    {
        await using var sql = await database.OpenConnectionAsync();
        return await sql.QuerySingleAsync<long>("""
            INSERT INTO file_tags
                (space_id, mount_id, file_id, tag_id, created_by_user_id, created_at, deleted_at)
            SELECT entry.space_id, entry.mount_id, file.id, @TagId, @UserId, @CreatedAt, @DeletedAt
            FROM files AS file
            JOIN directory_entries AS entry ON entry.id = file.id
            WHERE file.id = @FileId
            RETURNING id
            """, new
        {
            FileId = fileId,
            TagId = tagId,
            UserId = FolderRepositoryTestDatabase.UserId,
            CreatedAt = createdAt ?? FolderRepositoryTestDatabase.CreatedAt,
            DeletedAt = deletedAt,
        });
    }

    public async Task SetAnalysisPointersAsync(long fileId, long? metadataAnalysisId, long? thumbnailAnalysisId)
    {
        await using var sql = await database.OpenConnectionAsync();
        await sql.ExecuteAsync("""
            UPDATE files
            SET latest_metadata_analysis_id = @MetadataAnalysisId,
                latest_thumbnail_analysis_id = @ThumbnailAnalysisId
            WHERE id = @FileId
            """, new
        {
            FileId = fileId,
            MetadataAnalysisId = metadataAnalysisId,
            ThumbnailAnalysisId = thumbnailAnalysisId,
        });
    }

    public async Task<SeededShareLink> InsertShareLinkAsync(
        SeededEntry target,
        DateTimeOffset? createdAt = null,
        DateTimeOffset? updatedAt = null)
    {
        var created = createdAt ?? FolderRepositoryTestDatabase.CreatedAt;
        var updated = updatedAt ?? created;
        var publicId = Guid.CreateVersion7();
        var tokenHash = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
        await using var sql = await database.OpenConnectionAsync();
        var id = await sql.QuerySingleAsync<long>("""
            INSERT INTO share_links
                (public_id, space_id, mount_id, created_by_user_id, token_hash, target_type, file_id, folder_id,
                 status, allow_preview, allow_download, download_attempt_count, download_completed_count,
                 version, created_at, updated_at)
            SELECT @PublicId, entry.space_id, entry.mount_id, @UserId, @TokenHash,
                   entry.entry_type::text::target_type_t,
                   CASE WHEN entry.entry_type = 'FILE' THEN entry.id END,
                   CASE WHEN entry.entry_type = 'FOLDER' THEN entry.id END,
                   'ACTIVE'::share_link_status_t, true, true, 0, 0, 1, @CreatedAt, @UpdatedAt
            FROM directory_entries AS entry WHERE entry.id = @TargetId
            RETURNING id
            """, new
        {
            PublicId = publicId,
            UserId = FolderRepositoryTestDatabase.UserId,
            TokenHash = tokenHash,
            TargetId = target.Id,
            CreatedAt = created,
            UpdatedAt = updated,
        });
        return new SeededShareLink(id, publicId);
    }

    public async Task<SeededOutbox> InsertOutboxAsync(
        string eventType,
        DateTimeOffset? occurredAt = null,
        Guid? eventId = null,
        string payloadJson = "{}")
    {
        var time = occurredAt ?? FolderRepositoryTestDatabase.CreatedAt;
        var idEvent = eventId ?? Guid.CreateVersion7();
        await using var sql = await database.OpenConnectionAsync();
        var id = await sql.QuerySingleAsync<long>("""
            INSERT INTO outbox_events
                (event_id, event_type, event_version, payload_json, headers_json, status, attempts,
                 available_at, occurred_at, created_at)
            VALUES (@EventId, @EventType, 1, @PayloadJson::jsonb, '{}'::jsonb, 'PENDING'::outbox_status_t, 0,
                    @Time, @Time, @Time)
            RETURNING id
            """, new
        {
            EventId = idEvent,
            EventType = eventType,
            PayloadJson = payloadJson,
            Time = time,
        });
        return new SeededOutbox(id, idEvent);
    }

    public async Task EnsureAuditSchemaAsync()
    {
        await using var sql = await database.OpenConnectionAsync();
        await sql.ExecuteAsync("""
            DO $$
            BEGIN
                IF NOT EXISTS (SELECT 1 FROM pg_type WHERE typname = 'audit_actor_type_t') THEN
                    CREATE TYPE audit_actor_type_t AS ENUM ('USER', 'MCP', 'SYSTEM', 'ANONYMOUS');
                END IF;
                IF NOT EXISTS (SELECT 1 FROM pg_type WHERE typname = 'audit_outcome_t') THEN
                    CREATE TYPE audit_outcome_t AS ENUM ('SUCCESS', 'FAILURE', 'DENIED');
                END IF;
            END $$;

            CREATE TABLE IF NOT EXISTS audit_events (
                id BIGINT GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
                event_id UUID NOT NULL,
                source_event_id UUID NULL,
                event_type VARCHAR(150) NOT NULL,
                actor_type audit_actor_type_t NOT NULL,
                actor_user_id BIGINT NULL,
                actor_public_id UUID NULL,
                subject_type VARCHAR(100) NULL,
                subject_public_id UUID NULL,
                space_id BIGINT NULL,
                space_public_id UUID NULL,
                request_id VARCHAR(128) NULL,
                trace_id VARCHAR(64) NULL,
                ip_address_hash VARCHAR(128) NULL,
                user_agent_summary VARCHAR(255) NULL,
                outcome audit_outcome_t NOT NULL,
                reason_code VARCHAR(100) NULL,
                metadata_json JSONB NOT NULL DEFAULT '{}',
                occurred_at TIMESTAMPTZ NOT NULL,
                created_at TIMESTAMPTZ NOT NULL,
                CONSTRAINT ux_audit_events_event_id UNIQUE (event_id),
                CONSTRAINT chk_audit_events_event_type CHECK (btrim(event_type) <> ''),
                CONSTRAINT chk_audit_events_actor_public_id
                    CHECK (actor_type NOT IN ('USER', 'MCP') OR actor_public_id IS NOT NULL),
                CONSTRAINT chk_audit_events_denied_reason
                    CHECK (outcome <> 'DENIED' OR reason_code IS NOT NULL)
            );

            CREATE UNIQUE INDEX IF NOT EXISTS ux_audit_events_source_event
            ON audit_events (source_event_id, event_type) WHERE source_event_id IS NOT NULL;
            """);
    }

    public async Task TruncateAuditAsync()
    {
        await using var sql = await database.OpenConnectionAsync();
        await sql.ExecuteAsync("TRUNCATE TABLE audit_events RESTART IDENTITY");
    }

    public async Task<SeededAudit> InsertAuditAsync(
        Guid eventId,
        string eventType,
        string actorType,
        long? actorUserId,
        Guid? actorPublicId,
        string? subjectType,
        Guid? subjectPublicId,
        long? spaceId,
        Guid? spacePublicId,
        string outcome = "SUCCESS",
        string? reasonCode = null,
        string metadataJson = "{}",
        DateTimeOffset? occurredAt = null,
        DateTimeOffset? createdAt = null)
    {
        var occurred = occurredAt ?? FolderRepositoryTestDatabase.CreatedAt;
        await using var sql = await database.OpenConnectionAsync();
        var id = await sql.QuerySingleAsync<long>("""
            INSERT INTO audit_events
                (event_id, event_type, actor_type, actor_user_id, actor_public_id, subject_type,
                 subject_public_id, space_id, space_public_id, outcome, reason_code, metadata_json,
                 occurred_at, created_at)
            VALUES (@EventId, @EventType, @ActorType::audit_actor_type_t, @ActorUserId, @ActorPublicId,
                    @SubjectType, @SubjectPublicId, @SpaceId, @SpacePublicId, @Outcome::audit_outcome_t,
                    @ReasonCode, @MetadataJson::jsonb, @OccurredAt, @CreatedAt)
            RETURNING id
            """, new
        {
            EventId = eventId,
            EventType = eventType,
            ActorType = actorType,
            ActorUserId = actorUserId,
            ActorPublicId = actorPublicId,
            SubjectType = subjectType,
            SubjectPublicId = subjectPublicId,
            SpaceId = spaceId,
            SpacePublicId = spacePublicId,
            Outcome = outcome,
            ReasonCode = reasonCode,
            MetadataJson = metadataJson,
            OccurredAt = occurred,
            CreatedAt = createdAt ?? occurred,
        });
        return new SeededAudit(id, eventId);
    }

    public async Task<TrashOperationRow?> FindOperationAsync(long id)
    {
        await using var sql = await database.OpenConnectionAsync();
        object? row = await sql.QuerySingleOrDefaultAsync(
            OperationSelect + " WHERE o.id = @Id", new { Id = id });
        return row is null ? null : ToTrashOperationRow(row);
    }

    public async Task<TrashOperationRow> ReadOperationAsync(long id) =>
        await FindOperationAsync(id) ?? throw new InvalidOperationException($"Trash operation {id} was not found.");

    public async Task<IReadOnlyList<TrashOperationRow>> ReadOperationRowsAsync()
    {
        await using var sql = await database.OpenConnectionAsync();
        var rows = await sql.QueryAsync(OperationSelect + " ORDER BY o.id");
        return rows.Select(row => ToTrashOperationRow((object)row)).AsList();
    }

    public static async Task<IReadOnlyList<AuditEventRow>> ReadAuditRowsAsync(NpgsqlConnection sql)
    {
        var rows = await sql.QueryAsync(AuditSelect + " ORDER BY id");
        return rows.Select(row => ToAuditEventRow((object)row)).AsList();
    }

    public static async Task<AuditEventRow?> FindAuditAsync(NpgsqlConnection sql, Guid eventId)
    {
        object? row = await sql.QuerySingleOrDefaultAsync(
            AuditSelect + " WHERE event_id = @EventId", new { EventId = eventId });
        return row is null ? null : ToAuditEventRow(row);
    }

    private static TrashOperationRow ToTrashOperationRow(object raw)
    {
        dynamic row = raw;
        return new(
        (long)row.id,
        (Guid)row.public_id,
        (long)row.space_id,
        (long)row.mount_id,
        (long?)row.requested_by_user_id,
        (string)row.operation_type,
        (string)row.target_type,
        (long?)row.file_id,
        (long?)row.folder_id,
        (string)row.status,
        (string?)row.cursor,
        (long)row.processed_count,
        (int)row.attempt,
        (string?)row.worker_id,
        (DateTimeOffset?)row.lease_expires_at,
        (string?)row.last_error_code,
        (DateTimeOffset)row.created_at,
        (DateTimeOffset)row.updated_at,
        (DateTimeOffset?)row.started_at,
        (DateTimeOffset?)row.completed_at,
        (Guid)row.space_public_id,
        (Guid)row.mount_public_id,
        (Guid?)row.requester_public_id,
        (Guid)row.target_public_id);
    }

    private static AuditEventRow ToAuditEventRow(object raw)
    {
        dynamic row = raw;
        return new(
            (long)row.id,
            (Guid)row.event_id,
            (Guid?)row.source_event_id,
            (string)row.event_type,
            (string)row.actor_type,
            (long?)row.actor_user_id,
            (Guid?)row.actor_public_id,
            (string?)row.subject_type,
            (Guid?)row.subject_public_id,
            (long?)row.space_id,
            (Guid?)row.space_public_id,
            (string)row.outcome,
            (string?)row.reason_code,
            (string)row.metadata_json,
            (DateTimeOffset)row.occurred_at,
            (DateTimeOffset)row.created_at);
    }

    internal static string Label(Enum value) =>
        new PostgresEnumNameTranslator().TranslateMemberName(value.ToString());
}
