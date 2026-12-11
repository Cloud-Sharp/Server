using CloudSharp.Core.Common.Actors;
using FluentResults;

namespace CloudSharp.Core.Abstractions.Persistence.FileAnalyses;

public sealed record FileAnalysisRetryAudit(
    Guid PreviousAnalysisPublicId,
    Guid NewAnalysisPublicId,
    long SpaceId,
    Guid SpacePublicId,
    CurrentActor Actor,
    string? Reason);

/// <summary>수동 재시도의 행위자와 사유를 새 실행과 같은 트랜잭션에 등록한다.</summary>
public interface IFileAnalysisAuditWriter
{
    /// <summary>Mount 경로의 사유는 null이며 관리자 경로는 요청 사유를 포함한다.</summary>
    Task<Result> RecordRetryAsync(
        FileAnalysisRetryAudit audit, CancellationToken cancellationToken = default);
}
