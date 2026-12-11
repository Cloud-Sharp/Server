using CloudSharp.Core.Abstractions.Storage;
using FluentResults;

namespace CloudSharp.Core.Abstractions.Processing;

public sealed record MetadataExtractionResult(
    string Group,
    string? Label = null,
    string? MimeType = null,
    double? Score = null,
    string? WarningCode = null);

public interface IMetadataExtractor
{
    /// <summary>
    /// 트랜잭션 밖에서 원문의 유형 판별 값을 얻는다. WarningCode가 있는 성공은 부분 성공이다.
    /// 처리 실패는 ErrorCode를 담은 실패로 반환한다. 미리보기 종류와 결과 JSON은 호출자가 정한다.
    /// </summary>
    Task<Result<MetadataExtractionResult>> ExtractAsync(
        FileStorageReference source, TimeSpan timeout, CancellationToken cancellationToken = default);
}
