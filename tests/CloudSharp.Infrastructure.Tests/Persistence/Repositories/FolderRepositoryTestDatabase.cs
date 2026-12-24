using CloudSharp.Core.Abstractions.Observability;
using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using CloudSharp.Core.Abstractions.Persistence.Trash;
using System.Data;
using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Abstractions.Persistence.FileAnalyses;
using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Abstractions.Persistence.Tags;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.Domain.Tags;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Repositories.Files;
using CloudSharp.Infrastructure.Persistence.Repositories.Contents;
using CloudSharp.Infrastructure.Persistence.Repositories.Trash;
using CloudSharp.Infrastructure.Persistence.Transactions;
using CloudSharp.Infrastructure.Tests.Persistence.Repositories.ShareLinks;
using Dapper;
using FluentResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Npgsql;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories;

/// <summary>
/// Folder·Content 저장소 계약 테스트가 공유하는 PostgreSQL 환경이다. 케이스마다 <see cref="ResetAsync"/>로
/// Mount와 항목을 격리하고, scope와 독립 연결은 호출자가 각자 만든다.
/// </summary>
internal sealed class FolderRepositoryTestDatabase(
    string applicationName,
    int trashRetentionBatchSize = 100) : IAsyncDisposable
{
    public const long SpaceId = 1;
    public const long OtherSpaceId = 2;
    public const long UserId = 1;
    public const long OtherUserId = 2;

    public static readonly DateTimeOffset CreatedAt = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    public static readonly DateTimeOffset TrashedAt = CreatedAt.AddHours(1);
    public static readonly DateTimeOffset PurgedAt = CreatedAt.AddHours(2);
    public static readonly DateTimeOffset UpdatedAt = CreatedAt.AddHours(3);
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    private readonly ShareLinkTestLogCollector logCollector = new();
    private RepositoryDatabase? postgres;
    private ServiceProvider? services;

    public string ConnectionString => postgres!.ConnectionString;

    public ShareLinkTestLogCollector Logs => logCollector;

    /// <summary>Space S의 ACTIVE Mount M이다.</summary>
    public long MountId { get; private set; }

    /// <summary>Space S의 다른 ACTIVE Mount N이다.</summary>
    public long OtherMountId { get; private set; }

    /// <summary>다른 Space의 ACTIVE Mount X이다.</summary>
    public long ForeignMountId { get; private set; }

    public async Task StartAsync(DbTransactionInterceptor? interceptor = null)
    {
        postgres = await RepositoryDatabase.CreateAsync(applicationName);
        services = CreateServices(ConnectionString, trashRetentionBatchSize, logCollector, interceptor);

        await using var scope = CreateScope();
        await scope.Context.Database.EnsureCreatedAsync();
        await using var sql = await OpenConnectionAsync();
        await sql.ExecuteAsync("""
            INSERT INTO users (id, public_id, email, normalized_email, password_hash, created_at, updated_at)
            VALUES (@UserId, @UserPublicId, 'folder-test@example.com', 'FOLDER-TEST@EXAMPLE.COM', 'test-hash', @CreatedAt, @CreatedAt),
                   (@OtherUserId, @OtherUserPublicId, 'folder-other@example.com', 'FOLDER-OTHER@EXAMPLE.COM', 'test-hash', @CreatedAt, @CreatedAt);

            INSERT INTO spaces (id, public_id, owner_user_id, name, created_at, updated_at)
            VALUES (@SpaceId, @SpacePublicId, @UserId, 'Folder test space', @CreatedAt, @CreatedAt),
                   (@OtherSpaceId, @OtherSpacePublicId, @UserId, 'Other space', @CreatedAt, @CreatedAt);
            """, new
            {
                UserId,
                OtherUserId,
                SpaceId,
                OtherSpaceId,
                CreatedAt,
                UserPublicId = Guid.CreateVersion7(),
                OtherUserPublicId = Guid.CreateVersion7(),
                SpacePublicId = Guid.CreateVersion7(),
                OtherSpacePublicId = Guid.CreateVersion7(),
            });
        await sql.ExecuteAsync(
            "SELECT setval(pg_get_serial_sequence('spaces', 'id'), (SELECT MAX(id) FROM spaces));");
    }

    /// <summary>항목과 태그, Mount를 지우고 기본 Mount M·N·X를 다시 저장한다.</summary>
    public async Task ResetAsync()
    {
        await using var sql = await OpenConnectionAsync();
        await sql.ExecuteAsync("""
            UPDATE spaces
            SET status = 'ACTIVE'::space_status_t, version = 1, updated_at = @CreatedAt,
                storage_used_bytes = 0, storage_reserved_bytes = 0,
                archived_at = NULL, deleting_at = NULL, deleted_at = NULL
            WHERE id = ANY(@SpaceIds);
            """, new { SpaceIds = new[] { SpaceId, OtherSpaceId }, CreatedAt });
        await sql.ExecuteAsync(
            "TRUNCATE TABLE outbox_events, mount_user_grants, file_analyses, file_tags, tags, directory_entries, files, folders, mounts RESTART IDENTITY CASCADE");
        await sql.ExecuteAsync("DELETE FROM spaces WHERE id NOT IN (@SpaceId, @OtherSpaceId);",
            new { SpaceId, OtherSpaceId });
        var ids = (await sql.QueryAsync<(long Id, long SpaceId)>("""
            INSERT INTO mounts (public_id, space_id, name, visibility, created_at, updated_at)
            VALUES (@MountPublicId, @SpaceId, 'Mount M', 'PRIVATE', @CreatedAt, @CreatedAt),
                   (@OtherMountPublicId, @SpaceId, 'Mount N', 'PRIVATE', @CreatedAt, @CreatedAt),
                   (@ForeignMountPublicId, @OtherSpaceId, 'Mount X', 'PRIVATE', @CreatedAt, @CreatedAt)
            RETURNING id, space_id;
            """, new
            {
                SpaceId,
                OtherSpaceId,
                CreatedAt,
                MountPublicId = Guid.CreateVersion7(),
                OtherMountPublicId = Guid.CreateVersion7(),
                ForeignMountPublicId = Guid.CreateVersion7(),
            })).OrderBy(row => row.Id).ToArray();

        Assert.That(ids.Select(row => row.SpaceId), Is.EqualTo(new[] { SpaceId, SpaceId, OtherSpaceId }));
        (MountId, OtherMountId, ForeignMountId) = (ids[0].Id, ids[1].Id, ids[2].Id);
    }

    public FolderRepositoryScope CreateScope() => new(services!.CreateAsyncScope());

    /// <summary>저장소의 scope와 무관한 독립 연결을 만든다.</summary>
    public async Task<NpgsqlConnection> OpenConnectionAsync()
    {
        var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    /// <summary>표시 이름과 비교 이름을 구분해 저장하며, lifecycle 상태에 맞는 시각을 기본으로 채운다.</summary>
    public async Task<SeededEntry> InsertFolderAsync(
        long mountId,
        long? parentFolderId,
        string name,
        string? normalizedName = null,
        ContentLifecycleStatus status = ContentLifecycleStatus.Active,
        long version = 1,
        DateTimeOffset? createdAt = null,
        DateTimeOffset? updatedAt = null,
        DateTimeOffset? trashedAt = null,
        DateTimeOffset? purgedAt = null,
        Guid? publicId = null)
    {
        var created = createdAt ?? CreatedAt;
        DateTimeOffset? trashed = RequiresTrashedAt(status) ? trashedAt ?? TrashedAt : null;
        DateTimeOffset? purged = status == ContentLifecycleStatus.Purged ? purgedAt ?? PurgedAt : null;
        var folderPublicId = publicId ?? Guid.CreateVersion7();
        await using var sql = await OpenConnectionAsync();
        var id = await sql.QuerySingleAsync<long>(FolderInsertSql, new
        {
            PublicId = folderPublicId,
            MountId = mountId,
            ParentFolderId = parentFolderId,
            Name = name,
            NormalizedName = normalizedName ?? name.ToUpperInvariant(),
            Status = ToLabel(status),
            UserId,
            Version = version,
            CreatedAt = created,
            UpdatedAt = updatedAt ?? UpdatedAt,
            TrashedAt = trashed,
            PurgedAt = purged,
        });
        return new SeededEntry(id, folderPublicId);
    }

    public async Task<SeededEntry> InsertFileAsync(
        long mountId,
        long? parentFolderId,
        string name,
        string? normalizedName = null,
        ContentLifecycleStatus status = ContentLifecycleStatus.Active,
        long version = 1,
        FileScanStatus scanStatus = FileScanStatus.Pending,
        string storageProvider = "local",
        string? storageObjectKey = null,
        long sizeBytes = 128,
        string? mimeType = "application/octet-stream",
        string? sha256Checksum = null,
        DateTimeOffset? malwareReleasedAt = null,
        long? trashOperationId = null,
        long? latestMetadataAnalysisId = null,
        long? latestThumbnailAnalysisId = null,
        DateTimeOffset? createdAt = null,
        DateTimeOffset? updatedAt = null,
        DateTimeOffset? trashedAt = null,
        DateTimeOffset? purgedAt = null,
        Guid? publicId = null)
    {
        var filePublicId = publicId ?? Guid.CreateVersion7();
        DateTimeOffset? trashed = RequiresTrashedAt(status) ? trashedAt ?? TrashedAt : null;
        DateTimeOffset? purged = status == ContentLifecycleStatus.Purged ? purgedAt ?? PurgedAt : null;
        await using var sql = await OpenConnectionAsync();
        var id = await sql.QuerySingleAsync<long>(FileInsertSql, new
        {
            PublicId = filePublicId,
            MountId = mountId,
            ParentFolderId = parentFolderId,
            Name = name,
            NormalizedName = normalizedName ?? name.ToUpperInvariant(),
            Status = ToLabel(status),
            UserId,
            Version = version,
            CreatedAt = createdAt ?? CreatedAt,
            UpdatedAt = updatedAt ?? UpdatedAt,
            TrashedAt = trashed,
            PurgedAt = purged,
            StorageProvider = storageProvider,
            StorageObjectKey = storageObjectKey ?? $"files/{filePublicId:N}",
            SizeBytes = sizeBytes,
            MimeType = mimeType,
            Sha256Checksum = sha256Checksum,
            ScanStatus = ToLabel(scanStatus),
            MalwareReleasedAt = malwareReleasedAt,
            LatestMetadataAnalysisId = latestMetadataAnalysisId,
            LatestThumbnailAnalysisId = latestThumbnailAnalysisId,
        });
        if (trashOperationId is { } operationId)
        {
            // 항목과 작업이 서로 참조하므로 대상 파일, 작업, 항목의 작업 ID 순으로 연결한다.
            await sql.ExecuteAsync("""
                INSERT INTO trash_operations
                    (id, public_id, space_id, mount_id, operation_type, target_type, file_id, created_at, updated_at)
                SELECT @operationId, @operationPublicId, space_id, mount_id, 'TRASH', 'FILE', id, created_at, updated_at
                FROM directory_entries WHERE id = @id;
                UPDATE directory_entries SET trash_operation_id = @operationId WHERE id = @id;
                """, new { id, operationId, operationPublicId = Guid.CreateVersion7() });
        }
        return new SeededEntry(id, filePublicId);
    }

    public async Task<long> InsertFileAnalysisAsync(
        long fileId,
        FileAnalysisType analysisType = FileAnalysisType.MalwareScan,
        FileAnalysisStatus status = FileAnalysisStatus.Pending,
        DateTimeOffset? createdAt = null,
        int schemaVersion = 1,
        int executionSequence = 1,
        string? provider = null,
        string? modelVersion = null,
        Guid? jobId = null,
        string? resultJson = null,
        string? errorCode = null,
        int attempt = 0,
        DateTimeOffset? startedAt = null,
        DateTimeOffset? completedAt = null,
        Guid? publicId = null)
    {
        await using var sql = await OpenConnectionAsync();
        return await sql.QuerySingleAsync<long>("""
            INSERT INTO file_analyses
                (public_id, file_id, mount_id, analysis_type, status, schema_version, provider, model_version,
                 execution_sequence, job_id, result_json, error_code, attempt, created_at, started_at, completed_at)
            SELECT @PublicId, file.id, file.mount_id, @AnalysisType::analysis_type_t, @Status::analysis_status_t,
                   @SchemaVersion, @Provider, @ModelVersion, @ExecutionSequence, @JobId, @ResultJson::jsonb,
                   @ErrorCode, @Attempt, @CreatedAt, @StartedAt, @CompletedAt
            FROM files AS file
            WHERE file.id = @FileId
            RETURNING id;
            """, new
            {
                PublicId = publicId ?? Guid.CreateVersion7(),
                FileId = fileId,
                AnalysisType = ToLabel(analysisType),
                Status = ToLabel(status),
                SchemaVersion = schemaVersion,
                Provider = provider,
                ModelVersion = modelVersion,
                ExecutionSequence = executionSequence,
                JobId = jobId,
                ResultJson = resultJson,
                ErrorCode = errorCode,
                Attempt = attempt,
                CreatedAt = createdAt ?? CreatedAt,
                StartedAt = startedAt,
                CompletedAt = completedAt,
            });
    }

    /// <summary>
    /// <paramref name="parentFolderId"/> 아래에 <paramref name="count"/>단계 폴더 사슬을 저장하고 최상위부터
    /// 순서대로 반환한다. 상태는 사슬 안의 단계(1부터)로 정한다.
    /// </summary>
    public async Task<IReadOnlyList<SeededEntry>> InsertFolderChainAsync(
        long mountId,
        long? parentFolderId,
        int count,
        Func<int, ContentLifecycleStatus>? statusAt = null)
    {
        await using var sql = await OpenConnectionAsync();
        // 부모 FK는 문장 끝에서 검사하므로 항목과 하위 유형 행을 한 문장으로 함께 저장한다.
        var ids = (await sql.QueryAsync<long>("""
            WITH entry AS (
                INSERT INTO directory_entries
                    (id, public_id, space_id, mount_id, parent_folder_id, entry_type, name, normalized_name,
                     lifecycle_status, created_by_user_id, created_at, updated_at, trashed_at)
                SELECT base + lvl, gen_random_uuid(),
                       (SELECT space_id FROM mounts WHERE id = @MountId), @MountId,
                       CASE WHEN lvl = 1 THEN @ParentFolderId ELSE base + lvl - 1 END,
                       'FOLDER', 'Level ' || (base + lvl)::text, 'LEVEL ' || (base + lvl)::text,
                       @ActiveLabel::content_lifecycle_status_t, @UserId, @CreatedAt, @UpdatedAt, NULL
                FROM generate_series(1, @Count) AS lvl
                CROSS JOIN LATERAL (SELECT COALESCE(MAX(id), 0) FROM directory_entries) AS m(base)
                RETURNING id, public_id
            )
            INSERT INTO folders (id, mount_id)
            SELECT entry.id, @MountId FROM entry
            RETURNING id;
            """, new
        {
            MountId = mountId,
            ParentFolderId = parentFolderId,
            Count = count,
            ActiveLabel = ToLabel(ContentLifecycleStatus.Active),
            UserId,
            CreatedAt,
            UpdatedAt,
        })).OrderBy(id => id).ToArray();

        Assert.That(ids.Length, Is.EqualTo(count));
        var rows = (await sql.QueryAsync<(long Id, Guid PublicId)>(
            "SELECT id, public_id FROM directory_entries WHERE id = ANY(@Ids) ORDER BY id",
            new { Ids = ids })).ToArray();
        await sql.ExecuteAsync(
            "SELECT setval(pg_get_serial_sequence('directory_entries', 'id'), (SELECT MAX(id) FROM directory_entries))");

        // 상태 변형은 사슬을 저장한 뒤 별도 UPDATE로 둔다. TRASHED 이상은 trashed_at이 필요하다.
        if (statusAt is not null)
        {
            foreach (var row in rows.Select((entry, index) => (entry, level: index + 1)))
            {
                var status = statusAt(row.level);
                if (status == ContentLifecycleStatus.Active)
                {
                    continue;
                }

                await sql.ExecuteAsync("""
                    UPDATE directory_entries
                    SET lifecycle_status = @Status::content_lifecycle_status_t,
                        trashed_at = CASE WHEN @Status IN ('TRASHED', 'RESTORING', 'PURGING', 'PURGED') THEN @TrashedAt ELSE trashed_at END,
                        purged_at = CASE WHEN @Status = 'PURGED' THEN @PurgedAt ELSE purged_at END
                    WHERE id = @Id
                    """, new { Id = row.entry.Id, Status = ToLabel(status), TrashedAt, PurgedAt });
            }
        }

        return rows.Select(row => new SeededEntry(row.Id, row.PublicId)).ToArray();
    }

    /// <summary>같은 Mount의 두 폴더가 서로를 부모로 가리키는 순환을 SQL로 만든다.</summary>
    public async Task<(SeededEntry First, SeededEntry Second)> InsertFolderCycleAsync(long mountId)
    {
        var first = await InsertFolderAsync(mountId, null, "Cycle first");
        var second = await InsertFolderAsync(mountId, first.Id, "Cycle second");
        await using var sql = await OpenConnectionAsync();
        await sql.ExecuteAsync(
            "UPDATE directory_entries SET parent_folder_id = @Second WHERE id = @First",
            new { First = first.Id, Second = second.Id });
        return (first, second);
    }

    /// <summary>잘못된 저장값인 순환이나 101단계 사슬을 만들고, 조회에 넣을 사슬의 시작 폴더 ID를 반환한다.</summary>
    public async Task<long> InsertBrokenChainAsync(BrokenChainShape shape, long mountId) => shape switch
    {
        BrokenChainShape.Cycle => (await InsertFolderCycleAsync(mountId)).First.Id,
        _ => (await InsertFolderChainAsync(mountId, null, 101))[^1].Id,
    };

    /// <summary>연결 문자열마다 저장소를 갖춘 컨테이너를 만든다. 케이스 전용 데이터베이스도 같은 구성을 쓴다.</summary>
    private static ServiceProvider CreateServices(
        string connectionString,
        int trashRetentionBatchSize,
        ShareLinkTestLogCollector? logCollector,
        DbTransactionInterceptor? interceptor)
    {
        var services = new ServiceCollection();
        services.AddPostgreSqlPersistence(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:PostgreSql"] = connectionString,
                ["Workers:TrashRetention:BatchSize"] = trashRetentionBatchSize.ToString(),
            })
            .Build());
        if (interceptor is not null)
        {
            services.ConfigureDbContext<AppDbContext>(options => options.AddInterceptors(interceptor));
        }

        services.AddLogging(logging =>
        {
            logging.SetMinimumLevel(LogLevel.Trace);
            if (logCollector is not null)
            {
                logging.AddProvider(logCollector);
            }
        });
        services.TryAddScoped<IFileReader, FileReader>();
        services.TryAddScoped<IAdminFileReader, AdminFileReader>();
        services.TryAddScoped<IScanPendingFileReader, ScanPendingFileReader>();
        services.TryAddScoped<IFileWriter, FileWriter>();
        services.TryAddScoped<IFileAnnotationReader, FileAnnotationReader>();
        services.TryAddScoped<IFileAccessReader, FileAccessReader>();
        services.TryAddScoped<IMalwareScanPolicyReader, MalwareScanPolicyReader>();
        return services.BuildServiceProvider();
    }

    public async ValueTask DisposeAsync()
    {
        await using var database = postgres;
        if (services is not null)
        {
            await services.DisposeAsync();
        }
    }

    /// <summary>저장 로직과 같은 변역기로 lifecycle 상태의 PostgreSQL 라벨을 만든다.</summary>
    internal static string ToLabel(ContentLifecycleStatus status) =>
        new PostgresEnumNameTranslator().TranslateMemberName(status.ToString());

    internal static string ToLabel(FileScanStatus status) =>
        new PostgresEnumNameTranslator().TranslateMemberName(status.ToString());

    internal static string ToLabel(FileAnalysisType analysisType) =>
        new PostgresEnumNameTranslator().TranslateMemberName(analysisType.ToString());

    internal static string ToLabel(FileAnalysisStatus status) =>
        new PostgresEnumNameTranslator().TranslateMemberName(status.ToString());

    internal static string ToLabel(TagStatus status) =>
        new PostgresEnumNameTranslator().TranslateMemberName(status.ToString());

    internal static bool RequiresTrashedAt(ContentLifecycleStatus status) =>
        status is ContentLifecycleStatus.Trashed or ContentLifecycleStatus.Restoring
            or ContentLifecycleStatus.Purging or ContentLifecycleStatus.Purged;

    private const string FolderInsertSql = """
        WITH entry AS (
            INSERT INTO directory_entries
                (public_id, space_id, mount_id, parent_folder_id, entry_type, name, normalized_name, lifecycle_status,
                 created_by_user_id, version, created_at, updated_at, trashed_at, purged_at)
            VALUES (@PublicId, (SELECT space_id FROM mounts WHERE id = @MountId), @MountId, @ParentFolderId, 'FOLDER',
                    @Name, @NormalizedName, @Status::content_lifecycle_status_t, @UserId, @Version, @CreatedAt, @UpdatedAt,
                    @TrashedAt, @PurgedAt)
            RETURNING id
        )
        INSERT INTO folders (id, mount_id)
        SELECT entry.id, @MountId FROM entry
        RETURNING id;
        """;

    private const string FileInsertSql = """
        WITH entry AS (
            INSERT INTO directory_entries
                (public_id, space_id, mount_id, parent_folder_id, entry_type, name, normalized_name, lifecycle_status,
                 created_by_user_id, version, created_at, updated_at, trashed_at, purged_at)
            VALUES (@PublicId, (SELECT space_id FROM mounts WHERE id = @MountId), @MountId, @ParentFolderId, 'FILE',
                    @Name, @NormalizedName, @Status::content_lifecycle_status_t, @UserId, @Version, @CreatedAt, @UpdatedAt,
                    @TrashedAt, @PurgedAt)
            RETURNING id
        )
        INSERT INTO files
            (id, mount_id, storage_provider, storage_object_key, size_bytes, mime_type, checksum_sha256,
             scan_status, malware_released_at, latest_metadata_analysis_id, latest_thumbnail_analysis_id)
        SELECT entry.id, @MountId, @StorageProvider, @StorageObjectKey, @SizeBytes, @MimeType, @Sha256Checksum,
               @ScanStatus::file_scan_status_t, @MalwareReleasedAt, @LatestMetadataAnalysisId, @LatestThumbnailAnalysisId
        FROM entry
        RETURNING id;
        """;
}

internal sealed record SeededEntry(long Id, Guid? PublicId);

/// <summary>사슬이 100단계 안에서 최상위 폴더로 끝나지 않는 두 가지 저장 손상 형태다.</summary>
public enum BrokenChainShape
{
    Cycle,
    HundredAndOne,
}

/// <summary>저장소와 트랜잭션 구성 요소를 하나의 요청 scope로 묶는다.</summary>
internal sealed class FolderRepositoryScope(AsyncServiceScope scope) : IAsyncDisposable
{
    public AppDbContext Context => scope.ServiceProvider.GetRequiredService<AppDbContext>();
    public DapperDbSession Session => scope.ServiceProvider.GetRequiredService<DapperDbSession>();
    public IContentTreeLock TreeLock => scope.ServiceProvider.GetRequiredService<IContentTreeLock>();
    public IContentNameConflictReader NameConflicts =>
        scope.ServiceProvider.GetRequiredService<IContentNameConflictReader>();

    public IFolderReader Folders => scope.ServiceProvider.GetRequiredService<IFolderReader>();
    public IFolderAncestryReader Ancestry => scope.ServiceProvider.GetRequiredService<IFolderAncestryReader>();
    public IFolderAncestryBatchReader AncestryBatch =>
        scope.ServiceProvider.GetRequiredService<IFolderAncestryBatchReader>();

    public IFolderHeightReader Heights => scope.ServiceProvider.GetRequiredService<IFolderHeightReader>();
    public IFolderWriter Writer => scope.ServiceProvider.GetRequiredService<IFolderWriter>();
    public IFileReader FileReader => scope.ServiceProvider.GetRequiredService<IFileReader>();
    public IAdminFileReader AdminFiles => scope.ServiceProvider.GetRequiredService<IAdminFileReader>();
    public IScanPendingFileReader ScanPendingFiles => scope.ServiceProvider.GetRequiredService<IScanPendingFileReader>();
    public IFileWriter FileWriter => scope.ServiceProvider.GetRequiredService<IFileWriter>();
    public IFileAnnotationReader FileAnnotations => scope.ServiceProvider.GetRequiredService<IFileAnnotationReader>();
    public IFileAccessReader FileAccess => scope.ServiceProvider.GetRequiredService<IFileAccessReader>();
    public IMalwareScanPolicyReader MalwareScanPolicies => scope.ServiceProvider.GetRequiredService<IMalwareScanPolicyReader>();
    public IContentChildrenReader Children => scope.ServiceProvider.GetRequiredService<IContentChildrenReader>();
    public IActiveContentChildrenReader ActiveChildren =>
        scope.ServiceProvider.GetRequiredService<IActiveContentChildrenReader>();
    public IContentSearchReader ContentSearch => scope.ServiceProvider.GetRequiredService<IContentSearchReader>();
    public ITagListReader TagLists => scope.ServiceProvider.GetRequiredService<ITagListReader>();
    public ITagReader Tags => scope.ServiceProvider.GetRequiredService<ITagReader>();
    public ITagNameConflictReader TagNameConflicts => scope.ServiceProvider.GetRequiredService<ITagNameConflictReader>();
    public ITagWriter TagWriter => scope.ServiceProvider.GetRequiredService<ITagWriter>();
    public IFileTagReader FileTags => scope.ServiceProvider.GetRequiredService<IFileTagReader>();
    public IFileTagWriter FileTagWriter => scope.ServiceProvider.GetRequiredService<IFileTagWriter>();
    public IFileAnalysisAutoTagReader AutoTagReader => scope.ServiceProvider.GetRequiredService<IFileAnalysisAutoTagReader>();
    public IFileAnalysisWriter AnalysisWriter => scope.ServiceProvider.GetRequiredService<IFileAnalysisWriter>();
    public IFileAnalysisReader AnalysisReader => scope.ServiceProvider.GetRequiredService<IFileAnalysisReader>();
    public IFileAnalysisMaintenanceReader AnalysisMaintenance =>
        scope.ServiceProvider.GetRequiredService<IFileAnalysisMaintenanceReader>();
    public IFailedFileAnalysisReader FailedAnalyses =>
        scope.ServiceProvider.GetRequiredService<IFailedFileAnalysisReader>();
    public IFileAnalysisAuditWriter AnalysisAudit =>
        scope.ServiceProvider.GetRequiredService<IFileAnalysisAuditWriter>();
    public IFileAnalysisAuditAlerts AnalysisAuditAlerts =>
        scope.ServiceProvider.GetRequiredService<IFileAnalysisAuditAlerts>();
    public IFileAnalysisResultPointerWriter ResultPointers =>
        scope.ServiceProvider.GetRequiredService<IFileAnalysisResultPointerWriter>();
    public IShareLinkReader ShareLinkReader => scope.ServiceProvider.GetRequiredService<IShareLinkReader>();
    public IShareLinkListReader ShareLinkList => scope.ServiceProvider.GetRequiredService<IShareLinkListReader>();
    public IShareLinkAccessReader ShareLinkAccess =>
        scope.ServiceProvider.GetRequiredService<IShareLinkAccessReader>();
    public IShareLinkDownloadCounter ShareLinkDownloadCounter =>
        scope.ServiceProvider.GetRequiredService<IShareLinkDownloadCounter>();
    public IShareLinkMaintenanceReader ShareLinkMaintenance =>
        scope.ServiceProvider.GetRequiredService<IShareLinkMaintenanceReader>();
    public IShareLinkWriter ShareLinks => scope.ServiceProvider.GetRequiredService<IShareLinkWriter>();
    public IShareLinkRevoker Revoker => scope.ServiceProvider.GetRequiredService<IShareLinkRevoker>();
    public IShareLinkCleaner ShareLinkCleaner => scope.ServiceProvider.GetRequiredService<IShareLinkCleaner>();
    public ITrashOperationWriter Trash => scope.ServiceProvider.GetRequiredService<ITrashOperationWriter>();
    public ITrashOperationReader TrashReader => scope.ServiceProvider.GetRequiredService<ITrashOperationReader>();
    public ITrashTreeReader TrashTree => scope.ServiceProvider.GetRequiredService<ITrashTreeReader>();
    public ITrashListReader TrashList => scope.ServiceProvider.GetRequiredService<ITrashListReader>();
    public ITrashRetentionReader TrashRetention =>
        scope.ServiceProvider.GetRequiredService<ITrashRetentionReader>();
    public ITrashOperationAuditWriter TrashAudit =>
        scope.ServiceProvider.GetRequiredService<ITrashOperationAuditWriter>();
    public IPurgedContentCleaner PurgedContent =>
        scope.ServiceProvider.GetRequiredService<IPurgedContentCleaner>();
    public IUnitOfWork UnitOfWork => scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
    public ITransactionExecutor Executor => scope.ServiceProvider.GetRequiredService<ITransactionExecutor>();

    /// <summary>실행기의 READ COMMITTED 트랜잭션 안에서 포트를 호출하고 포트 결과를 그대로 돌려준다.</summary>
    public async Task<Result<T>> ExecutePortAsync<T>(
        Func<CancellationToken, Task<Result<T>>> port, CancellationToken cancellationToken = default)
    {
        var executed = await Executor.ExecuteAsync(port, cancellationToken: cancellationToken);
        return executed.IsSuccess ? executed.Value : Result.Fail<T>(executed.Errors);
    }

    /// <summary>scope의 연결이 현재 트랜잭션에서 쓰는 PostgreSQL 세션 ID를 반환한다.</summary>
    public async Task<int> GetBackendPidAsync(CancellationToken cancellationToken = default) =>
        await Session.Connection.QuerySingleAsync<int>(Session.CreateCommand(
            "SELECT pg_backend_pid()", cancellationToken: cancellationToken));

    /// <summary>scope의 연결과 현재 트랜잭션으로 SQL을 실행한다. 저장 직전·직후의 등록 상태를 확인할 때 쓴다.</summary>
    public Task<int> ExecuteSqlAsync(
        string sql, object? parameters = null, CancellationToken cancellationToken = default) =>
        Session.Connection.ExecuteAsync(Session.CreateCommand(sql, parameters, cancellationToken: cancellationToken));

    /// <summary>scope의 연결과 현재 트랜잭션으로 행을 읽는다.</summary>
    public async Task<IReadOnlyList<T>> QuerySqlAsync<T>(
        string sql, object? parameters = null, CancellationToken cancellationToken = default) =>
        (await Session.Connection.QueryAsync<T>(Session.CreateCommand(sql, parameters, cancellationToken: cancellationToken)))
        .AsList();

    /// <summary>scope의 연결과 현재 트랜잭션으로 directory_entries 행을 읽는다. 저장 전·직후의 등록 상태를 확인할 때 쓴다.</summary>
    public Task<EntryRow?> FindEntryAsync(long id, CancellationToken cancellationToken = default) =>
        FolderRepositoryAssertions.FindEntryAsync(this, id, cancellationToken);

    /// <summary>scope의 연결과 현재 트랜잭션으로 PublicId로 directory_entries 행 수를 센다.</summary>
    public Task<int> CountEntriesAsync(Guid publicId, CancellationToken cancellationToken = default) =>
        Session.Connection.ExecuteScalarAsync<int>(Session.CreateCommand(
            "SELECT COUNT(*) FROM directory_entries WHERE public_id = @PublicId",
            new { PublicId = publicId },
            cancellationToken: cancellationToken));

    public ValueTask DisposeAsync() => scope.DisposeAsync();
}
