using CloudSharp.Core.Domain.FileAnalyses;
using FluentResults;

namespace CloudSharp.Core.Abstractions.Persistence.FileAnalyses;

public sealed record FileAnalysisResultPointerUpdate(bool Updated, bool PreviousPointerWasEmpty);

public interface IFileAnalysisResultPointerWriter
{
    /// <summary>
    /// 활성 트랜잭션에서 COMPLETED·PARTIAL METADATA 또는 THUMBNAIL 결과를 반영한다.
    /// 해당 포인터가 비어 있거나 지정 실행의 순서가 더 클 때만 옮긴다.
    /// 포인터를 옮겼는지와 그 직전 포인터가 비었는지를 반환하며 파일 버전과 다른 필드는 보존한다.
    /// </summary>
    Task<Result<FileAnalysisResultPointerUpdate>> TryAdvanceAsync(
        FileAnalysis analysis, CancellationToken cancellationToken = default);
}
