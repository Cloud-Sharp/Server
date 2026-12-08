using CloudSharp.Core.Domain.Folders;
using FluentResults;
using File = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Core.Abstractions.Persistence.Trash;

public sealed record TrashTreeBatch(
    IReadOnlyList<Folder> Folders,
    IReadOnlyList<File> Files,
    string? NextCursor);

public interface ITrashTreeReader
{
    /// <summary>
    /// 작업 유형과 cursor에 맞는 하위 항목의 독립 snapshot을 읽는다. 루트는 제외한다.
    /// RESTORE는 루트가 가리키는 TRASH 작업의 항목만 포함한다. PURGE는 TRASHED 항목과, 저장소 삭제가 끝나지 않은
    /// 이 작업의 PURGING 파일, 하위 항목이 모두 PURGED가 된 PURGING 폴더만 포함한다.
    /// </summary>
    Task<Result<TrashTreeBatch>> ReadBatchAsync(
        TrashOperationSnapshot operation, long? originalTrashOperationId,
        CancellationToken cancellationToken = default);
}
