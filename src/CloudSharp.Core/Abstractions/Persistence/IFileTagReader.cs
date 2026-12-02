using CloudSharp.Core.Domain.Tags;
using FluentResults;

namespace CloudSharp.Core.Abstractions.Persistence;

public interface IFileTagReader
{
    /// <summary>파일 내부 ID로 삭제 시각이 없는 연결을 독립 snapshot으로 읽는다.</summary>
    Task<Result<IReadOnlyList<FileTag>>> ReadActiveAsync(long fileId, CancellationToken cancellationToken = default);
}
