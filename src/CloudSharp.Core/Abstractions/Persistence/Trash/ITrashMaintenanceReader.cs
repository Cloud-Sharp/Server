using FluentResults;

namespace CloudSharp.Core.Abstractions.Persistence.Trash;

public interface ITrashMaintenanceReader
{
    /// <summary>현재 트랜잭션에서 작업을 잠그고 최신 상태를 읽는다. 사라진 작업은 null이다.</summary>
    Task<Result<TrashOperationSnapshot?>> ReadForUpdateAsync(
        Guid operationPublicId, CancellationToken cancellationToken = default);

    /// <summary>
    /// 재시도 대기가 끝난 FAILED, lease가 만료된 PROCESSING, 전달이 지연된 PENDING 후보를 배치 조회한다.
    /// 소진된 작업을 다시 시도할 수 있는지는 호출자가 확인한다.
    /// </summary>
    Task<Result<IReadOnlyList<TrashOperationSnapshot>>> ReadDueAsync(
        DateTimeOffset now, CancellationToken cancellationToken = default);
}
