using CloudSharp.Core.Domain.TrashOperations;
using FluentResults;

namespace CloudSharp.Core.Abstractions.Persistence.Trash;

public interface ITrashOperationWriter
{
    /// <summary>활성 트랜잭션에서 작업을 등록하고 할당된 내부 ID를 반환한다.</summary>
    Task<Result<long>> AddAsync(
        TrashOperation operation, CancellationToken cancellationToken = default);

    /// <summary>
    /// 활성 트랜잭션에서 관찰한 작업 상태·lease·진행 상태가 여전히 일치할 때 변경을 등록한다.
    /// 다른 처리자가 먼저 변경했으면 성공한 false를 반환한다.
    /// </summary>
    Task<Result<bool>> TryUpdateAsync(
        TrashOperation operation,
        TrashOperationSnapshot observed,
        CancellationToken cancellationToken = default);
}
