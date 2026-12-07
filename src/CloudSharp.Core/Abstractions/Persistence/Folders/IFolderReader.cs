using CloudSharp.Core.Domain.Folders;
using FluentResults;

namespace CloudSharp.Core.Abstractions.Persistence.Folders;

public sealed record FolderReadSnapshot(Folder Folder, Guid? ParentFolderPublicId);

/// <summary>지정 Mount 안의 폴더와 부모 PublicId를 독립 snapshot으로 읽는다.</summary>
public interface IFolderReader
{
    /// <summary>폴더가 없거나 지정 Mount에 속하지 않으면 성공한 null이다. 공개할 수 있는 상태인지는 호출자가 판단한다.</summary>
    Task<Result<FolderReadSnapshot?>> ReadAsync(
        long mountId,
        Guid folderPublicId,
        CancellationToken cancellationToken = default);
}
