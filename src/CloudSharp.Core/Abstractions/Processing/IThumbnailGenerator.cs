using CloudSharp.Core.Abstractions.Storage;
using FluentResults;

namespace CloudSharp.Core.Abstractions.Processing;

public sealed record ThumbnailGenerationResult(
    string StorageObjectKey,
    string? ContentType = null,
    int? Width = null,
    int? Height = null,
    long? SizeBytes = null,
    string? WarningCode = null);

/// <summary>데이터베이스 트랜잭션 밖에서 썸네일 자산을 생성하고 삭제한다.</summary>
public interface IThumbnailGenerator
{
    /// <summary>
    /// IMAGE·VIDEO의 썸네일을 파일과 실행 PublicId로 정해지는 위치에 쓴다.
    /// 같은 실행은 같은 key를 쓴다. WarningCode가 있는 성공은 부분 성공이고 처리 실패에는 ErrorCode가 담긴다.
    /// </summary>
    Task<Result<ThumbnailGenerationResult>> GenerateAsync(
        FileStorageReference source,
        Guid filePublicId,
        Guid analysisPublicId,
        string previewKind,
        TimeSpan timeout,
        CancellationToken cancellationToken = default);

    /// <summary>호출자가 폐기를 확정한 썸네일 자산 한 건을 key로 삭제한다. 이미 없는 자산은 성공이다.</summary>
    Task<Result> DeleteAsync(string storageObjectKey, CancellationToken cancellationToken = default);
}
