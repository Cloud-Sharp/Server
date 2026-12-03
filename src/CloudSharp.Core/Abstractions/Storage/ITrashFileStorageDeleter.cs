using FluentResults;
using File = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Core.Abstractions.Storage;

/// <summary>파일의 저장 객체와 파생 자산을 트랜잭션 밖에서 삭제한다. 이미 없는 객체는 성공으로 처리한다.</summary>
public interface ITrashFileStorageDeleter
{
    Task<Result> DeleteAsync(File file, CancellationToken cancellationToken = default);
}
