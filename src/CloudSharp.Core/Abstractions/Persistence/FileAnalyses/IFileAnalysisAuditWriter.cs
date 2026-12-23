using CloudSharp.Core.Common.Actors;
using CloudSharp.Core.Domain.FileAnalyses;
using FluentResults;

namespace CloudSharp.Core.Abstractions.Persistence.FileAnalyses;

/// <summary><paramref name="OccurredAt"/>은 새 실행의 생성 시각이다.</summary>
public sealed record FileAnalysisRetryAudit(
    Guid FilePublicId,
    Guid MountPublicId,
    FileAnalysisType AnalysisType,
    Guid PreviousAnalysisPublicId,
    Guid NewAnalysisPublicId,
    long SpaceId,
    Guid SpacePublicId,
    CurrentActor Actor,
    string? Reason,
    DateTimeOffset OccurredAt);

/// <summary><paramref name="OccurredAt"/>은 파일에 악성 판정을 반영한 시각이다.</summary>
public sealed record FileMalwareDetectionAudit(
    Guid FilePublicId,
    Guid MountPublicId,
    Guid AnalysisPublicId,
    long SpaceId,
    Guid SpacePublicId,
    DateTimeOffset OccurredAt);

/// <summary>
/// 활성 트랜잭션에 감사 한 건을 등록한다. 입력에 담긴 값만 쓰고 추가로 조회하지 않으며, 저장과 커밋은 호출자가 맡는다.
/// 활성 트랜잭션 밖에서 호출하면 programmer error다.
/// </summary>
public interface IFileAnalysisAuditWriter
{
    /// <summary>수동 재시도를 등록한다. Mount 경로의 사유는 null이며 관리자 경로는 요청 사유를 포함한다.</summary>
    Task<Result> RecordRetryAsync(
        FileAnalysisRetryAudit audit, CancellationToken cancellationToken = default);

    /// <summary>파일의 검사 상태를 PENDING에서 MALICIOUS로 바꾼 전이를 시스템 행위로 등록한다.</summary>
    Task<Result> RecordMalwareDetectionAsync(
        FileMalwareDetectionAudit audit, CancellationToken cancellationToken = default);
}
