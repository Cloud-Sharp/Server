using FluentResults;
using File = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Core.Abstractions.Persistence.Files;

public sealed record FileReadSnapshot(File File, Guid? ParentFolderPublicId);

/// <summary>지정 Mount 안의 파일과 부모 PublicId를 독립 snapshot으로 읽는다.</summary>
public interface IFileReader
{
    /// <summary>파일이 없거나 지정 Mount 밖에 있으면 성공한 null이다. 공개할 수 있는 상태인지는 호출자가 판단한다.</summary>
    Task<Result<FileReadSnapshot?>> ReadAsync(
        long mountId,
        Guid filePublicId,
        CancellationToken cancellationToken = default);

    /// <summary>Mount 범위 없이 내부 ID로 파일을 읽는다. 파일이나 폴더가 아니면 성공한 null이다.</summary>
    Task<Result<File?>> FindByIdAsync(long fileId, CancellationToken cancellationToken = default);
}
