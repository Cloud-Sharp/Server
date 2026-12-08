using FluentResults;

namespace CloudSharp.Core.Abstractions.Persistence.Trash;

/// <summary>
/// 영구 삭제 메타데이터의 집합 단위 정리를 현재 트랜잭션에 등록한다. 같은 실행에서는
/// <see cref="DeleteCompletedOperationsAsync"/>를 먼저 호출한다. 항목을 대상으로 한 작업 행이 남아 있으면
/// RESTRICT 외래 키 때문에 그 항목을 지울 수 없기 때문이다.
/// </summary>
public interface IPurgedContentCleaner
{
    /// <summary>보존 기간이 끝난 PURGED 행을 관련 행, 하위 항목, 상위 항목 순서로 정리한다.</summary>
    Task<Result> DeleteExpiredContentAsync(
        DateTimeOffset purgedAtCutoff, CancellationToken cancellationToken = default);

    /// <summary>
    /// 보존 기간이 끝난 COMPLETED 작업 중 참조가 없거나 PURGED 항목만 참조하는 작업을 정리한다.
    /// 남은 PURGED 항목의 참조는 먼저 해제한다.
    /// </summary>
    Task<Result> DeleteCompletedOperationsAsync(
        DateTimeOffset completedAtCutoff, CancellationToken cancellationToken = default);
}
