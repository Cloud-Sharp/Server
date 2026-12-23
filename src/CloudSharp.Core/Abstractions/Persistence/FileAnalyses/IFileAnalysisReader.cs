using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Domain.FileAnalyses;
using FluentResults;

namespace CloudSharp.Core.Abstractions.Persistence.FileAnalyses;

public sealed record FileAnalysisReadSnapshot(
    FileAnalysis Analysis,
    Guid SpacePublicId,
    Guid MountPublicId);

/// <summary>분석 실행을 독립 snapshot으로 읽는다. 실행의 SpaceId는 소속 Mount에서 읽는다.</summary>
public interface IFileAnalysisReader
{
    /// <summary>Worker·관리자 범위에서 실행을 읽는다. 실행이 없으면 성공한 null을 반환한다.</summary>
    Task<Result<FileAnalysisReadSnapshot?>> ReadAsync(
        Guid analysisPublicId, CancellationToken cancellationToken = default);

    /// <summary>지정 Mount에서 실행을 읽는다. 실행이 없거나 범위 밖에 있으면 성공한 null을 반환한다.</summary>
    Task<Result<FileAnalysisReadSnapshot?>> ReadAsync(
        long mountId, Guid analysisPublicId, CancellationToken cancellationToken = default);

    /// <summary>스캔 취소 대상처럼 내부 ID로 식별한 실행을 읽는다. 실행이 없으면 성공한 null을 반환한다.</summary>
    Task<Result<FileAnalysis?>> FindByIdAsync(
        long analysisId, CancellationToken cancellationToken = default);

    /// <summary>상태와 스키마 버전에 관계없이 파일·유형의 순서가 가장 큰 실행을 읽는다.</summary>
    Task<Result<FileAnalysis?>> FindLatestAsync(
        long fileId, FileAnalysisType analysisType, CancellationToken cancellationToken = default);

    /// <summary>지정 파일에 실행 이력이 하나 이상 있는 분석 유형을 읽는다.</summary>
    Task<Result<IReadOnlySet<FileAnalysisType>>> ReadExistingTypesAsync(
        long fileId, CancellationToken cancellationToken = default);

    /// <summary>
    /// 최신 실행의 상태와 관계없이 파일에 반영된 METADATA 결과를 읽는다. 파일이나 반영된 결과가 없으면 성공한 null을,
    /// 결과에 미리보기 종류가 없으면 PreviewKind가 null인 snapshot을 반환한다.
    /// </summary>
    Task<Result<FileMetadataReadSnapshot?>> ReadAppliedMetadataAsync(
        long fileId, CancellationToken cancellationToken = default);
}
