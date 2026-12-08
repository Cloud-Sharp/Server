using System.Globalization;
using System.Text.Json;
using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Domain.Files;
using FluentResults;
using Microsoft.Extensions.DependencyInjection;
using File = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Benchmarks.Sql.Scenarios.FilePorts;

/// <summary>
/// File 포트(RP-36·37·39·41~44)를 50만 파일과 124만 분석 행에서 측정한다. RP-38·40은 아직 SQL을 보내지 않아 케이스가 없다.
/// 기대 조건은 2026-12 검토에서 정한 인덱스 사용(RP-44의 idx_file_analyses_waiting_scan)을 고정한다. RP-39의 folders 조인 제거,
/// RP-43의 정렬 인덱스, EF 관례 FK 인덱스 제거는 검토만 하고 적용하지 않은 안이라 대안 SQL과 변형으로 남긴다.
/// [File Repository](../../../../docs/repositories/file-repositories.md)
/// </summary>
internal sealed class FilePortsScenario : SqlBenchScenario
{
    private const long MountId = 1;
    private const long FirstFileId = 100_000_000;

    /// <summary>깊이 100 사슬의 가장 깊은 폴더(900099)에 있는 파일이다.</summary>
    private const long DeepFileId = 99_000_001;

    /// <summary>Mount 1의 3단계 폴더(10003)에 있는 ACTIVE·PASSED 파일이다. 조상은 10003, 1001, 1이다.</summary>
    private const long ShallowFileNumber = 2;

    private static readonly DateTimeOffset FirstCreatedAt = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>FileAccessReader의 FindByIdAsync SQL에서 ancestry의 두 folders 조인만 뺀 것이다.</summary>
    private const string AccessByIdWithoutFolderJoinSql = """
        WITH RECURSIVE target AS (
            SELECT entry.id, entry.public_id, entry.space_id, entry.mount_id, entry.parent_folder_id,
                   entry.name, entry.normalized_name, entry.lifecycle_status, entry.created_by_user_id,
                   entry.trash_operation_id, entry.version, entry.created_at, entry.updated_at,
                   entry.trashed_at, entry.purged_at,
                   storage.storage_provider, storage.storage_object_key, storage.size_bytes,
                   storage.mime_type, storage.checksum_sha256, storage.scan_status, storage.malware_released_at,
                   mount.status AS mount_status, space.status AS space_status
            FROM directory_entries AS entry
            JOIN files AS storage
                ON storage.id = entry.id AND storage.mount_id = entry.mount_id
            JOIN mounts AS mount
                ON mount.id = entry.mount_id AND mount.space_id = entry.space_id
            JOIN spaces AS space ON space.id = mount.space_id
            WHERE entry.entry_type = 'FILE'::directory_entry_type_t
              AND entry.id = @file_id
        ),
        ancestry AS (
            SELECT parent.id, parent.public_id, parent.name, parent.lifecycle_status,
                   parent.parent_folder_id, parent.mount_id, 1 AS depth
            FROM target
            JOIN directory_entries AS parent
                ON parent.id = target.parent_folder_id AND parent.mount_id = target.mount_id
            UNION ALL
            SELECT parent.id, parent.public_id, parent.name, parent.lifecycle_status,
                   parent.parent_folder_id, parent.mount_id, ancestry.depth + 1
            FROM ancestry
            JOIN directory_entries AS parent
                ON parent.id = ancestry.parent_folder_id AND parent.mount_id = ancestry.mount_id
            WHERE ancestry.depth < 100
        )
        SELECT target.id AS "Id", target.public_id AS "PublicId", target.space_id AS "SpaceId",
               target.mount_id AS "MountId", target.parent_folder_id AS "ParentFolderId",
               target.name AS "Name", target.normalized_name AS "NormalizedName",
               target.lifecycle_status AS "LifecycleStatus", target.created_by_user_id AS "CreatedByUserId",
               target.trash_operation_id AS "TrashOperationId", target.version AS "Version",
               target.created_at AS "CreatedAt", target.updated_at AS "UpdatedAt",
               target.trashed_at AS "TrashedAt", target.purged_at AS "PurgedAt",
               target.storage_provider AS "StorageProvider", target.storage_object_key AS "StorageObjectKey",
               target.size_bytes AS "SizeBytes", target.mime_type AS "MimeType",
               target.checksum_sha256 AS "Sha256Checksum", target.scan_status AS "ScanStatus",
               target.malware_released_at AS "MalwareReleasedAt",
               target.mount_status AS "MountStatus", target.space_status AS "SpaceStatus",
               ancestry.id AS "AncestorId", ancestry.public_id AS "AncestorPublicId",
               ancestry.name AS "AncestorName", ancestry.lifecycle_status AS "AncestorStatus",
               ancestry.parent_folder_id AS "AncestorParentFolderId"
        FROM target
        LEFT JOIN ancestry ON TRUE
        ORDER BY ancestry.depth
        """;

    public override string Name => "file-ports";

    public override string Description =>
        "File ports RP-36/37/39/41~44 on 500k files in 20 Mounts (62% in one Mount with 11k folders and a 100-deep chain) "
        + "and 1.24M analyses with a 50k-file MALWARE_SCAN backlog, 1.75k MALICIOUS files and 436k PASSED files.";

    public override string SeedFile => "Scenarios/FilePorts/seed.sql";

    public override IReadOnlyDictionary<string, string> DefaultParameters { get; } = new Dictionary<string, string>
    {
        ["files"] = "500000",
        ["backlog_files"] = "50000",
        ["after_cutoff_files"] = "1000",
        ["pending_metadata_files"] = "20000",
    };

    public override void Define(ScenarioBuilder builder, ScenarioParameters parameters)
    {
        var files = parameters.GetInt64("files");
        var backlogFiles = parameters.GetInt64("backlog_files");
        var scanCutoff = CreatedAt(files - parameters.GetInt64("after_cutoff_files")).AddSeconds(30);
        var shallowFileId = FirstFileId + ShallowFileNumber;
        var backlogFileId = FirstFileId + FindActiveNumber(files - (backlogFiles / 2));

        // 한 건 조회. 공개 ID나 PK로 한 행을 찾고 부모 항목을 PK로 붙인다.
        builder.Port("rp-36-read", "RP-36 IFileReader.ReadAsync: a level-3 file in Mount 1 by PublicId",
                (services, cancellationToken) => services.GetRequiredService<IFileReader>()
                    .ReadAsync(MountId, EntryPublicId(shallowFileId), cancellationToken))
            .ExpectIndex("ux_directory_entries_public_id")
            .ExpectStatementCount(1);

        builder.Port("rp-41-find-by-id", "RP-41 IFileReader.FindByIdAsync: a level-3 file by internal id",
                (services, cancellationToken) => services.GetRequiredService<IFileReader>()
                    .FindByIdAsync(shallowFileId, cancellationToken))
            .ExpectStatementCount(1);

        builder.Port("rp-42-admin-detail", "RP-42 IAdminFileReader.FindByPublicIdAsync: a level-3 file without a Mount scope",
                (services, cancellationToken) => services.GetRequiredService<IAdminFileReader>()
                    .FindByPublicIdAsync(EntryPublicId(shallowFileId), cancellationToken))
            .ExpectIndex("ux_directory_entries_public_id")
            .ExpectStatementCount(1);

        // 접근 판정. 다운로드 Range 요청마다 부르는 경로다.
        builder.Port("rp-39-by-public-id-depth-3", "RP-39 IFileAccessReader.FindByPublicIdAsync: file below 3 ancestors",
                (services, cancellationToken) => services.GetRequiredService<IFileAccessReader>()
                    .FindByPublicIdAsync(MountId, EntryPublicId(shallowFileId), cancellationToken))
            .ExpectIndex("ux_directory_entries_public_id")
            .ExpectStatementCount(1);

        builder.Port("rp-39-by-id-depth-3", "RP-39 IFileAccessReader.FindByIdAsync: file below 3 ancestors",
                (services, cancellationToken) => services.GetRequiredService<IFileAccessReader>()
                    .FindByIdAsync(shallowFileId, cancellationToken))
            .ExpectStatementCount(1);

        builder.Port("rp-39-by-id-depth-100", "RP-39 IFileAccessReader.FindByIdAsync: file below 100 ancestors",
                (services, cancellationToken) => services.GetRequiredService<IFileAccessReader>()
                    .FindByIdAsync(DeepFileId, cancellationToken))
            .ExpectStatementCount(1);

        // RP-31처럼 사슬에서 folders 조인을 뺀 대안이다. 부모 FK(fk_entries_parent_folder)가 부모를 같은 Mount의 폴더로 보장한다.
        builder.Sql("rp-39-by-id-depth-3-no-folder-join", "RP-39 by id below 3 ancestors, ancestry without the folders join",
            AccessByIdWithoutFolderJoinSql, new Dictionary<string, object?> { ["file_id"] = shallowFileId });

        builder.Sql("rp-39-by-id-depth-100-no-folder-join", "RP-39 by id below 100 ancestors, ancestry without the folders join",
            AccessByIdWithoutFolderJoinSql, new Dictionary<string, object?> { ["file_id"] = DeepFileId });

        // 관리자 탐지 목록. 거르는 열(files.scan_status)과 정렬 열(directory_entries.created_at)이 다른 테이블에 있다.
        builder.Port("rp-43-malicious-first", "RP-43 IAdminFileReader.ReadAsync: MALICIOUS, first page of 50",
            (services, cancellationToken) => services.GetRequiredService<IAdminFileReader>()
                .ReadAsync(FileScanStatus.Malicious, null, null, 50, cancellationToken));

        builder.Port("rp-43-malicious-unreleased-deep", "RP-43 IAdminFileReader.ReadAsync: unreleased MALICIOUS, page after the middle",
            (services, cancellationToken) => services.GetRequiredService<IAdminFileReader>()
                .ReadAsync(FileScanStatus.Malicious, false, Cursor(files / 2 / 251 * 251), 50, cancellationToken));

        builder.Port("rp-43-passed-first", "RP-43 IAdminFileReader.ReadAsync: PASSED, first page of 50",
            (services, cancellationToken) => services.GetRequiredService<IAdminFileReader>()
                .ReadAsync(FileScanStatus.Passed, null, null, 50, cancellationToken));

        builder.Port("rp-43-passed-deep", "RP-43 IAdminFileReader.ReadAsync: PASSED, page after the middle",
            (services, cancellationToken) => services.GetRequiredService<IAdminFileReader>()
                .ReadAsync(FileScanStatus.Passed, null, Cursor((files / 2) + 1), 50, cancellationToken));

        builder.Port("rp-43-pending-first", "RP-43 IAdminFileReader.ReadAsync: PENDING (the 50k backlog), first page of 50",
            (services, cancellationToken) => services.GetRequiredService<IAdminFileReader>()
                .ReadAsync(FileScanStatus.Pending, null, null, 50, cancellationToken));

        // 스캔 중지 처리. 5만 건 backlog의 첫 batch다. 부분 인덱스가 계획 순서를 주어 batch 크기만큼만 읽는다.
        builder.Port("rp-44-first-batch", "RP-44 IScanPendingFileReader.ReadAsync: first batch of 100 from a 49k backlog",
                (services, cancellationToken) => services.GetRequiredService<IScanPendingFileReader>()
                    .ReadAsync(scanCutoff, 100, cancellationToken))
            .ExpectIndex("idx_file_analyses_waiting_scan")
            .ExpectMaxSharedBuffers(1_500);

        // 변경 등록. 저장까지 실행하고 롤백한다.
        builder.PortInRollbackTransaction("rp-37-scan-passed", "RP-41 then RP-37: FL-04 records PASSED on a backlog file and saves",
            (services, cancellationToken) => UpdateAndSaveAsync(
                services,
                async () => (await services.GetRequiredService<IFileReader>().FindByIdAsync(backlogFileId, cancellationToken)).Value,
                (file, now) => file.MarkScanPassed(now),
                cancellationToken));

        builder.PortInRollbackTransaction("rp-37-rename", "RP-36 then RP-37: FL-02 renames a level-3 file and saves",
            (services, cancellationToken) => UpdateAndSaveAsync(
                services,
                async () => (await services.GetRequiredService<IFileReader>()
                    .ReadAsync(MountId, EntryPublicId(shallowFileId), cancellationToken)).Value?.File,
                (file, now) => file.Rename("renamed-by-sqlbench.bin", now),
                cancellationToken));

        builder.Variant("rp-43-created-index",
            "add a FILE-only (created_at DESC, public_id DESC) index on directory_entries for RP-43's order",
            apply: "CREATE INDEX tmp_entries_file_created ON directory_entries (created_at DESC, public_id DESC) WHERE entry_type = 'FILE';",
            revert: "DROP INDEX tmp_entries_file_created;");

        builder.Variant("no-waiting-scan-index",
            "drop idx_file_analyses_waiting_scan to see what RP-44 costs with only idx_file_analyses_pending",
            apply: "DROP INDEX idx_file_analyses_waiting_scan;",
            revert: """
                CREATE INDEX idx_file_analyses_waiting_scan ON file_analyses (created_at, id)
                WHERE analysis_type = 'MALWARE_SCAN' AND status IN ('PENDING', 'PROCESSING');
                """);

        builder.Variant("no-ef-fk-indexes",
            "drop the three FK indexes EF adds by convention on files and file_analyses, to see whether any port uses them",
            apply: """
                DROP INDEX "IX_files_latest_metadata_analysis_id_id";
                DROP INDEX "IX_files_latest_thumbnail_analysis_id_id";
                DROP INDEX "IX_file_analyses_file_id_mount_id";
                """,
            revert: """
                CREATE INDEX "IX_files_latest_metadata_analysis_id_id" ON files (latest_metadata_analysis_id, id);
                CREATE INDEX "IX_files_latest_thumbnail_analysis_id_id" ON files (latest_thumbnail_analysis_id, id);
                CREATE INDEX "IX_file_analyses_file_id_mount_id" ON file_analyses (file_id, mount_id);
                """);
    }

    private static async Task<Result> UpdateAndSaveAsync(
        IServiceProvider services,
        Func<Task<File?>> read,
        Func<File, DateTimeOffset, Result> change,
        CancellationToken cancellationToken)
    {
        var file = await read() ?? throw new SqlBenchException("The seeded file was not found.");
        var observedVersion = file.Version;
        var changed = change(file, DateTimeOffset.UtcNow);
        if (changed.IsFailed)
        {
            return changed;
        }

        var registered = await services.GetRequiredService<IFileWriter>().UpdateAsync(file, observedVersion, cancellationToken);
        if (registered.IsFailed)
        {
            return registered;
        }

        return (await services.GetRequiredService<IUnitOfWork>().SaveChangesAsync(cancellationToken)).ToResult();
    }

    /// <summary>seed.sql의 수명 주기 규칙에서 ACTIVE인 가장 가까운 파일 번호다.</summary>
    private static long FindActiveNumber(long number)
    {
        while (number % 997 == 0 || number % 97 == 0 || number % 20 == 0)
        {
            number++;
        }

        return number;
    }

    /// <summary>seed.sql과 같은 생성 시각이다. 연속한 두 파일이 같은 시각을 쓴다.</summary>
    private static DateTimeOffset CreatedAt(long fileNumber) => FirstCreatedAt.AddMinutes((fileNumber / 2) * 2);

    /// <summary>seed.sql과 같은 결정적 PublicId다.</summary>
    private static Guid EntryPublicId(long id) =>
        Guid.Parse(string.Create(CultureInfo.InvariantCulture, $"00000000-0000-7000-8000-{id:x12}"));

    /// <summary>
    /// 파일 번호의 (생성 시각, PublicId) 위치 토큰이다. Infrastructure의 KeysetCursor와 같은 정규 JSON·base64url 형식이다.
    /// </summary>
    private static string Cursor(long fileNumber)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(new
        {
            v = 1,
            id = EntryPublicId(FirstFileId + fileNumber),
            t = CreatedAt(fileNumber).UtcTicks,
        });
        return Convert.ToBase64String(json).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}
