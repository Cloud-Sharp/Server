using CloudSharp.Core.Domain.DirectoryEntries;
using FluentResults;

namespace CloudSharp.Core.Abstractions.Persistence;

public sealed record FolderAncestor(long Id, Guid PublicId, ContentLifecycleStatus Status);

/// <summary>지정 Mount에서 해당 폴더를 첫 항목으로 하여 최상위 폴더까지의 사슬을 읽는다.</summary>
public interface IFolderAncestryReader
{
    Task<Result<IReadOnlyList<FolderAncestor>>> ReadAsync(
        long mountId,
        long folderId,
        CancellationToken cancellationToken = default);
}
