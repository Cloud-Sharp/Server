using FluentResults;

namespace CloudSharp.Core.Abstractions.Persistence.Tags;

public interface ITagNameConflictReader
{
    /// <summary>지정 Space의 활성 태그에서 같은 비교 이름을 찾는다. 수정 시 대상 태그를 제외한다.</summary>
    Task<Result<bool>> ExistsAsync(
        long spaceId,
        string normalizedName,
        long? excludedTagId,
        CancellationToken cancellationToken = default);
}
