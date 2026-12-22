using CloudSharp.Core.Domain.TrashOperations;
using FluentResults;

namespace CloudSharp.Core.Abstractions.Persistence.Trash;

public sealed record FailedTrashOperationReadItem(
    TrashOperationSnapshot Operation,
    Guid SpacePublicId,
    Guid MountPublicId);

public sealed record FailedTrashOperationReadPage(
    IReadOnlyList<FailedTrashOperationReadItem> Items,
    string? NextCursor);

public interface ITrashOperationReader
{
    /// <summary>지정 Space에서 작업을 조회한다. 다른 Space의 작업은 성공한 null로 반환한다.</summary>
    Task<Result<TrashOperationSnapshot?>> ReadAsync(
        long spaceId, Guid operationPublicId, CancellationToken cancellationToken = default);

    /// <summary>Worker 또는 관리자 범위에서 작업을 조회한다.</summary>
    Task<Result<TrashOperationSnapshot?>> ReadAsync(
        Guid operationPublicId, CancellationToken cancellationToken = default);

    /// <summary>같은 대상과 유형의 COMPLETED 이외 작업을 읽는다. FAILED도 포함한다.</summary>
    Task<Result<TrashOperationSnapshot?>> FindUnfinishedAsync(
        long mountId, long targetEntryId, TrashOperationType operationType,
        CancellationToken cancellationToken = default);

    /// <summary>지정 작업의 폴더 아래를 대상으로 하는, 더 먼저 생성된 미완료 작업이 있는지 확인한다.</summary>
    Task<Result<bool>> HasEarlierUnfinishedDescendantAsync(
        TrashOperationSnapshot operation, CancellationToken cancellationToken = default);

    /// <summary>
    /// 지정 작업보다 나중에 만들어졌고 루트가 지정 작업의 루트를 트리 안에 품는 PENDING 작업을
    /// 현재 트랜잭션에서 ID 순으로 잠그고 읽는다. 호출자는 잠금 후 각 작업의 전달 상태를 다시 확인한다.
    /// </summary>
    Task<Result<IReadOnlyList<TrashOperationSnapshot>>> ReadWaitingOnAsync(
        TrashOperationSnapshot operation, CancellationToken cancellationToken = default);

    /// <summary>모든 Space의 FAILED 작업을 마지막 변경 시각 내림차순과 PublicId 순으로 읽는다.</summary>
    Task<Result<FailedTrashOperationReadPage>> ReadFailedPageAsync(
        string? cursor, int limit, CancellationToken cancellationToken = default);
}
