namespace CloudSharp.Infrastructure.Persistence.Repositories.Trash;

internal static class TrashRootQuery
{
    // Space는 작업에서 읽는다. 항목의 mount_id와 space_id를 함께 거르면 플래너가 행 수를 너무 적게 추정해 Mount 전체를 읽는다.
    // 대상 열은 chk_trash_operations_target이 하나만 채우므로 COALESCE로 비교해 조인 키로 쓴다.
    internal const string EligibleRoots = """
        (
            SELECT entry.id, entry.public_id, operation.space_id, entry.mount_id, entry.parent_folder_id,
                   entry.entry_type, entry.name, entry.normalized_name, entry.trashed_at
            FROM directory_entries AS entry
            JOIN trash_operations AS operation
                ON operation.id = entry.trash_operation_id AND operation.mount_id = entry.mount_id
                   AND entry.id = COALESCE(operation.file_id, operation.folder_id)
            WHERE entry.lifecycle_status = 'TRASHED'::content_lifecycle_status_t
              AND operation.operation_type = 'TRASH'::trash_operation_type_t
        ) AS root
        """;
}
