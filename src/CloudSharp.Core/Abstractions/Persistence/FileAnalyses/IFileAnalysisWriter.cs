using CloudSharp.Core.Domain.FileAnalyses;
using FluentResults;

namespace CloudSharp.Core.Abstractions.Persistence.FileAnalyses;

/// <summary>활성 트랜잭션에서 분석 실행의 변경을 등록한다. 저장과 커밋은 호출자가 맡는다.</summary>
public interface IFileAnalysisWriter
{
    /// <summary>새 분석 실행을 등록한다. 실행 순서가 경합하면 저장에서 ANALYSIS_INVALID_STATE를 반환한다.</summary>
    Task<Result> AddAsync(FileAnalysis analysis, CancellationToken cancellationToken = default);

    /// <summary>
    /// 관찰한 상태와 JobId를 동시성 원본 값으로 등록한다. expectedJobId가 null이면 미할당 상태를 대조한다.
    /// 둘 중 하나라도 바뀌면 저장에서 PRECONDITION_FAILED를 반환한다.
    /// </summary>
    Task<Result> UpdateAsync(
        FileAnalysis analysis,
        FileAnalysisStatus expectedStatus,
        Guid? expectedJobId,
        CancellationToken cancellationToken = default);
}
