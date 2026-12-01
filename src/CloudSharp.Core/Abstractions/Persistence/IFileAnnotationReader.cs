using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.Domain.Tags;
using FluentResults;

namespace CloudSharp.Core.Abstractions.Persistence;

public sealed record FileAnnotationSnapshot(
    FileAnalysisStatus? LatestMetadataStatus,
    FileMetadataReadSnapshot? AppliedMetadata,
    bool HasAppliedThumbnail,
    FileAiMetadataReadSnapshot? AiMetadata,
    IReadOnlyList<FileTagReadSnapshot> Tags);

public sealed record FileMetadataReadSnapshot(string? PreviewKind);

/// <summary>최신 실행의 상태와 스키마 버전, 마지막으로 반영된 요약이다.</summary>
public sealed record FileAiMetadataReadSnapshot(FileAnalysisStatus Status, int SchemaVersion, string? AppliedSummary);

public sealed record FileTagReadSnapshot(
    Guid TagPublicId,
    string Name,
    string NormalizedName,
    string Color,
    FileTagSource Source,
    decimal? Confidence);

/// <summary>파일 내부 ID 집합의 분석 상태와 반영된 결과, 삭제되지 않은 활성 태그 연결을 함께 읽는다.</summary>
public interface IFileAnnotationReader
{
    /// <summary>결과에서 빠진 파일 ID에는 분석 정보와 태그가 없다.</summary>
    Task<Result<IReadOnlyDictionary<long, FileAnnotationSnapshot>>> ReadAsync(
        IReadOnlyCollection<long> fileIds,
        CancellationToken cancellationToken = default);
}
