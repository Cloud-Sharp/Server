using CloudSharp.Core.Domain.FileAnalyses;
using FluentResults;

namespace CloudSharp.Core.Abstractions.Persistence.FileAnalyses;

public sealed record FailedFileAnalysisReadItem(
    Guid AnalysisPublicId,
    FileAnalysisType AnalysisType,
    FileAnalysisStatus Status,
    string? ErrorCode,
    int Attempt,
    int ExecutionSequence,
    Guid FilePublicId,
    string FileName,
    DateTimeOffset CreatedAt,
    DateTimeOffset CompletedAt);

public sealed record AdminFailedFileAnalysisReadItem(
    FailedFileAnalysisReadItem Analysis,
    Guid SpacePublicId,
    Guid MountPublicId,
    string? Provider,
    string? ModelVersion);

public sealed record FailedFileAnalysisReadPage(
    IReadOnlyList<FailedFileAnalysisReadItem> Items,
    string? NextCursor);

public sealed record AdminFailedFileAnalysisReadPage(
    IReadOnlyList<AdminFailedFileAnalysisReadItem> Items,
    string? NextCursor);

/// <summary>
/// 파일·유형마다 스키마 버전에 관계없이 최신 실행을 고른 뒤 FAILED·PARTIAL만 읽는다.
/// ANALYSIS_SCAN_DISABLED·ANALYSIS_TARGET_UNAVAILABLE 실행, PURGING·PURGED 파일 및
/// DELETING·DELETED Space의 실행은 제외한다. 완료 시각과 분석 PublicId를 각각 내림차순으로 정렬한다.
/// Cursor는 저장 계층 위치 토큰이며, 잘못된 값은 CURSOR_INVALID를 반환한다.
/// 마지막 페이지의 NextCursor는 null이다.
/// </summary>
public interface IFailedFileAnalysisReader
{
    Task<Result<FailedFileAnalysisReadPage>> ReadMountPageAsync(
        long mountId,
        FileAnalysisType? analysisType,
        string? cursor,
        int limit,
        CancellationToken cancellationToken = default);

    Task<Result<AdminFailedFileAnalysisReadPage>> ReadAdminPageAsync(
        FileAnalysisType? analysisType,
        string? cursor,
        int limit,
        CancellationToken cancellationToken = default);
}
