using FluentResults;

namespace CloudSharp.Core.Abstractions.Persistence.Folders;

/// <summary>지정 Space에서 각 부모 폴더부터 최상위까지의 사슬을 일괄 조회한다.</summary>
public interface IFolderAncestryBatchReader
{
    /// <summary>결과의 키는 요청한 폴더의 내부 ID이며, 사슬의 첫 항목은 해당 폴더다.</summary>
    Task<Result<IReadOnlyDictionary<long, IReadOnlyList<FolderAncestor>>>> ReadAsync(
        long spaceId,
        IReadOnlyCollection<long> folderIds,
        CancellationToken cancellationToken = default);
}
