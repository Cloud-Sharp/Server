using System.Globalization;
using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Abstractions.Persistence.Folders;
using Microsoft.Extensions.DependencyInjection;

namespace CloudSharp.Benchmarks.Sql.Scenarios.FolderPorts;

/// <summary>
/// 폴더·콘텐츠 트리 포트(RP-29~34)를 큰 Mount에서 측정한다. 기대 조건은 2026-12 검토에서 정한 인덱스 사용을 고정한다.
/// [Folder Repository](../../../../docs/repositories/folder-repositories.md)
/// </summary>
internal sealed class FolderPortsScenario : SqlBenchScenario
{
    private const long SpaceId = 1;
    private const long MountId = 1;

    public override string Name => "folder-ports";

    public override string Description =>
        "Folder and content-tree ports RP-29~34 on one Mount with 41k folders (one chain 100 levels deep), "
        + "a 50,000-file folder and 470k more files, plus a second Mount with 105k entries.";

    public override string SeedFile => "Scenarios/FolderPorts/seed.sql";

    public override IReadOnlyDictionary<string, string> DefaultParameters { get; } = new Dictionary<string, string>
    {
        ["hot_folder_files"] = "50000",
        ["files_per_leaf_folder"] = "15",
        ["root_files"] = "20000",
        ["second_mount_files_per_folder"] = "20",
    };

    public override void Define(ScenarioBuilder builder, ScenarioParameters parameters)
    {
        builder.PortInRollbackTransaction("rp-29-lock-shared", "RP-29 IContentTreeLock: shared lock on the Mount row",
            (services, cancellationToken) => services.GetRequiredService<IContentTreeLock>()
                .AcquireAsync(MountId, ContentTreeLockMode.Shared, cancellationToken));

        builder.Port("rp-30-read-deep-folder", "RP-30 IFolderReader: the depth-100 folder by PublicId",
                (services, cancellationToken) => services.GetRequiredService<IFolderReader>()
                    .ReadAsync(MountId, FolderPublicId(200099), cancellationToken))
            .ExpectIndex("ux_directory_entries_public_id")
            .ExpectStatementCount(1);

        builder.Port("rp-31-ancestry-depth-100", "RP-31 IFolderAncestryReader: chain of the depth-100 folder",
                (services, cancellationToken) => services.GetRequiredService<IFolderAncestryReader>()
                    .ReadAsync(MountId, 200099, cancellationToken))
            .ExpectStatementCount(1)
            .ExpectMaxSharedBuffers(2_000);

        builder.Port("rp-31-ancestry-depth-4", "RP-31 IFolderAncestryReader: chain of a depth-4 folder",
            (services, cancellationToken) => services.GetRequiredService<IFolderAncestryReader>()
                .ReadAsync(MountId, 100001, cancellationToken));

        builder.Port("rp-32-batch-110-folders", "RP-32 IFolderAncestryBatchReader: 100 depth-4 folders in Mount 1 and 10 in Mount 2",
                (services, cancellationToken) => services.GetRequiredService<IFolderAncestryBatchReader>()
                    .ReadAsync(SpaceId, BatchFolderIds, cancellationToken))
            .ExpectStatementCount(1)
            .ExpectMaxSharedBuffers(10_000);

        builder.Port("rp-33-height-top-folder", "RP-33 IFolderHeightReader: folder 1 (920 subfolders, 59k files below), maxHeight 99",
                (services, cancellationToken) => services.GetRequiredService<IFolderHeightReader>()
                    .ExceedsAsync(MountId, 1, 99, cancellationToken))
            .ExpectIndex("idx_entries_child_folders")
            .ExpectMaxSharedBuffers(20_000);

        builder.Port("rp-33-height-hot-parent", "RP-33 IFolderHeightReader: folder 1001, parent of the 50,000-file folder, maxHeight 98",
                (services, cancellationToken) => services.GetRequiredService<IFolderHeightReader>()
                    .ExceedsAsync(MountId, 1001, 98, cancellationToken))
            .ExpectIndex("idx_entries_child_folders");

        builder.Port("rp-34-name-top-level", "RP-34 IContentNameConflictReader: occupied name at the Mount top level, excluding itself",
                (services, cancellationToken) => services.GetRequiredService<IContentNameConflictReader>()
                    .ExistsAsync(MountId, null, "FOLDER-25", 25, cancellationToken))
            .ExpectIndex("ux_entries_parent_name_live");

        builder.Port("rp-34-name-hot-folder", "RP-34 IContentNameConflictReader: free name in the 50,000-file folder",
                (services, cancellationToken) => services.GetRequiredService<IContentNameConflictReader>()
                    .ExistsAsync(MountId, 10001, "NEW-NAME", null, cancellationToken))
            .ExpectIndex("ux_entries_parent_name_live");

        builder.Variant("no-child-folder-index",
            "drop idx_entries_child_folders to see what RP-33 costs without it",
            apply: "DROP INDEX idx_entries_child_folders;",
            revert: "CREATE INDEX idx_entries_child_folders ON directory_entries (mount_id, parent_folder_id, id) INCLUDE (lifecycle_status) WHERE entry_type = 'FOLDER';");

        builder.Variant("no-ef-fk-indexes",
            "drop the two FK indexes that EF adds by convention, to check whether these ports use them",
            apply: """
                DROP INDEX "IX_directory_entries_parent_folder_id_mount_id";
                DROP INDEX "IX_directory_entries_mount_id_space_id";
                """,
            revert: """
                CREATE INDEX "IX_directory_entries_parent_folder_id_mount_id" ON directory_entries (parent_folder_id, mount_id);
                CREATE INDEX "IX_directory_entries_mount_id_space_id" ON directory_entries (mount_id, space_id);
                """);
    }

    private static readonly long[] BatchFolderIds =
        Enumerable.Range(0, 100).Select(index => 100001L + (300L * index))
            .Concat(Enumerable.Range(0, 10).Select(index => 4100001L + (500L * index)))
            .ToArray();

    /// <summary>seed.sql과 같은 결정적 PublicId다.</summary>
    private static Guid FolderPublicId(long id) =>
        Guid.Parse(string.Create(CultureInfo.InvariantCulture, $"00000000-0000-7000-8000-{id:x12}"));
}
