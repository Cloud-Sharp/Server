using FluentResults;

namespace CloudSharp.Core.Abstractions.Persistence.Contents;

/// <summary>지정 위치에서 비교 이름을 점유한 파일·폴더를 확인한다. 부모 ID가 null이면 Mount 최상위다.</summary>
public interface IContentNameConflictReader
{
    /// <summary>ACTIVE·TRASHING·RESTORING 항목이 점유하며 제외 ID는 수정 중인 항목 자체를 가리킨다.</summary>
    Task<Result<bool>> ExistsAsync(
        long mountId,
        long? parentFolderId,
        string normalizedName,
        long? excludedEntryId,
        CancellationToken cancellationToken = default);
}
