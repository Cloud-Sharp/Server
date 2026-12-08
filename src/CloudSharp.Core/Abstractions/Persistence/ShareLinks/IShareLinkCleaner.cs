using FluentResults;

namespace CloudSharp.Core.Abstractions.Persistence.ShareLinks;

public interface IShareLinkCleaner
{
    /// <summary>폐기 또는 만료 상태 시각이 보존 기준에 도달한 링크를 일괄 삭제한다.</summary>
    Task<Result<int>> DeleteEndedAsync(
        DateTimeOffset cutoff,
        int batchSize,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 영구 삭제 항목 정리(TR-09)의 트랜잭션에서, <c>purged_at</c>이 기준 시각 이전인 PURGED 항목을 대상으로 하는
    /// 링크를 메타데이터보다 먼저 삭제한다. 링크 행이 파일·폴더 행을 RESTRICT로 참조하기 때문이다.
    /// </summary>
    Task<Result> DeleteForPurgedContentAsync(
        DateTimeOffset purgedAtCutoff,
        CancellationToken cancellationToken = default);
}
