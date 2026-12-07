using CloudSharp.Core.Domain.FileAnalyses;
using FluentResults;

namespace CloudSharp.Core.Abstractions.Persistence.Files;

public sealed record FileAnnotationSnapshot(
    FileAnalysisStatus? LatestMetadataStatus,
    FileMetadataReadSnapshot? AppliedMetadata,
    bool HasAppliedThumbnail,
    IReadOnlyList<FileTagReadSnapshot> Tags);

public sealed record FileMetadataReadSnapshot(string? PreviewKind);

/// <summary>삭제되지 않은 연결이 가리키는 활성 Tag다. 사용자가 붙인 연결과 자동 태그 연결을 구분하지 않는다.</summary>
public sealed record FileTagReadSnapshot(
    Guid TagPublicId,
    string Name,
    string NormalizedName,
    string Color);

/// <summary>파일 내부 ID 집합의 분석 상태와 반영된 결과, 삭제되지 않은 활성 태그 연결을 함께 읽는다.</summary>
public interface IFileAnnotationReader
{
    /// <summary>결과에서 빠진 파일 ID에는 분석 정보와 태그가 없다.</summary>
    Task<Result<IReadOnlyDictionary<long, FileAnnotationSnapshot>>> ReadAsync(
        IReadOnlyCollection<long> fileIds,
        CancellationToken cancellationToken = default);
}
