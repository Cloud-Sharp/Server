namespace CloudSharp.Benchmarks.Sql.Scenarios.ListingIndexes;

/// <summary>조회 포트 구현 전 RP-45·46·48의 정렬과 페이지 경계를 계약에 맞춘 SQL로 측정한다.</summary>
internal sealed class ListingIndexesScenario : SqlBenchScenario
{
    public override string Name => "listing-indexes";
    public override string Description => "Content and tag listing SQL on a Space with 1M entries and 10k tags.";
    public override string SeedFile => "Scenarios/ListingIndexes/seed.sql";

    public override void Define(ScenarioBuilder builder, ScenarioParameters parameters)
    {
        builder.Sql("rp-45-root", "Mount root, folders first, most recently updated first",
            FirstPage("parent_folder_id IS NULL"))
            .ExpectIndex("idx_entries_mount_parent_updated")
            .ExpectMaxSharedBuffers(900);
        builder.Sql("rp-45-folder", "Folder with 100k files, most recently updated first",
            FirstPage("parent_folder_id = 1"))
            .ExpectIndex("idx_entries_mount_parent_updated")
            .ExpectMaxSharedBuffers(900);
        builder.Sql("rp-46-cursor", "Public file listing after a cursor in the middle of the folder, ascending",
            """
            SELECT e.id, e.mount_id, e.public_id, e.name, e.lifecycle_status, e.updated_at, parent.public_id,
                   f.size_bytes, f.mime_type, f.scan_status, f.malware_released_at
            FROM directory_entries e
            JOIN directory_entries parent ON parent.id = e.parent_folder_id
            JOIN files f ON f.id = e.id
            WHERE e.space_id = 1 AND e.mount_id = 1 AND e.parent_folder_id = 1
              AND e.entry_type = 'FILE' AND e.lifecycle_status = 'ACTIVE'
              AND (e.updated_at, e.public_id) > ('2026-01-01 03:30:00+00', '00000000-0000-7000-8000-00000000c4e1')
            ORDER BY e.updated_at, e.public_id LIMIT 101
            """)
            .ExpectIndex("idx_entries_mount_parent_updated")
            .ExpectMaxSharedBuffers(900);
        builder.Sql("rp-48-first", "Active tags, newest first",
            """
            SELECT * FROM tags WHERE space_id = 1 AND status = 'ACTIVE'
            ORDER BY created_at DESC, public_id DESC LIMIT 101
            """)
            .ExpectIndex("idx_tags_space_status_created")
            .ExpectMaxSharedBuffers(32);
        builder.Sql("rp-48-cursor", "Active tags after a cursor in the middle of the Space, ascending",
            """
            SELECT * FROM tags WHERE space_id = 1 AND status = 'ACTIVE'
              AND (created_at, public_id) > ('2026-01-01 00:20:00+00', '00000000-0000-7000-9000-0000000012c1')
            ORDER BY created_at, public_id LIMIT 101
            """)
            .ExpectIndex("idx_tags_space_status_created")
            .ExpectMaxSharedBuffers(32);

        builder.Variant("without-listing-indexes", "Drop both listing indexes, then create them again",
            apply: "DROP INDEX idx_entries_mount_parent_updated, idx_tags_space_status_created;",
            revert: """
                CREATE INDEX idx_entries_mount_parent_updated
                    ON directory_entries (mount_id, parent_folder_id, entry_type, updated_at, public_id)
                    WHERE lifecycle_status IN ('ACTIVE', 'TRASHING', 'RESTORING');
                CREATE INDEX idx_tags_space_status_created ON tags (space_id, status, created_at, public_id);
                """);
    }

    // 유형마다 최대 한 페이지를 읽은 뒤 폴더를 먼저 배치한다. enum 순서에 의존하지 않는다.
    // 최상위에서도 인덱스 순서로 읽도록 한 위치에서 고정된 parent_folder_id를 정렬에 포함한다.
    private static string FirstPage(string location) => $"""
        SELECT e.id, e.mount_id, e.public_id, e.name, e.lifecycle_status, e.updated_at, parent.public_id,
               f.size_bytes, f.mime_type, f.scan_status, f.malware_released_at
        FROM (VALUES ('FOLDER'::directory_entry_type_t, 0), ('FILE'::directory_entry_type_t, 1)) AS g(kind, priority)
        CROSS JOIN LATERAL (
            SELECT id, mount_id, public_id, parent_folder_id, name, lifecycle_status, updated_at
            FROM directory_entries
            WHERE space_id = 1 AND mount_id = 1 AND {location} AND entry_type = g.kind
              AND lifecycle_status IN ('ACTIVE', 'TRASHING', 'RESTORING')
            ORDER BY parent_folder_id DESC, updated_at DESC, public_id DESC LIMIT 101
        ) e
        LEFT JOIN directory_entries parent ON parent.id = e.parent_folder_id
        LEFT JOIN files f ON f.id = e.id
        ORDER BY g.priority, e.updated_at DESC, e.public_id DESC LIMIT 101
        """;
}
