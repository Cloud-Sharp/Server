using CloudSharp.Core.Domain.FileAnalyses;
using FluentResults;

namespace CloudSharp.Core.Abstractions.Messaging;

/// <summary>현재 업무 트랜잭션에서 파일 분석 Outbox 이벤트를 등록한다.</summary>
public interface IFileAnalysisEventWriter
{
    /// <summary>실행 PublicId와 유형을 담은 FileAnalysisPlanned와 UTC 전달 가능 시각을 기록한다.</summary>
    Task<Result> AddPlannedAsync(
        Guid analysisPublicId,
        FileAnalysisType analysisType,
        DateTimeOffset availableAt,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 종료 상태에 따라 FileAnalysisCompleted·FileAnalysisPartiallyCompleted·FileAnalysisFailed를 등록한다.
    /// 부분 성공의 경고 또는 실패 원인은 errorCode로 받는다.
    /// </summary>
    Task<Result> AddOutcomeAsync(
        Guid analysisPublicId,
        FileAnalysisType analysisType,
        FileAnalysisStatus status,
        string? errorCode,
        CancellationToken cancellationToken = default);
}
