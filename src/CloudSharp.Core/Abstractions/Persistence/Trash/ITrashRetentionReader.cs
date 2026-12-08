using CloudSharp.Core.UseCases.Trash;
using FluentResults;

namespace CloudSharp.Core.Abstractions.Persistence.Trash;

public sealed record TrashRetentionCandidate(long SpaceId, long MountId, TrashTarget Target);

public interface ITrashRetentionReader
{
    /// <summary>
    /// 보존 기준에 도달한 휴지통 루트를 오래된 순서로 배치 조회한다.
    /// 보관 Scope는 포함하고 DELETING·DELETED Space는 제외한다.
    /// </summary>
    Task<Result<IReadOnlyList<TrashRetentionCandidate>>> ReadExpiredAsync(
        DateTimeOffset trashedAtCutoff, CancellationToken cancellationToken = default);
}
