using CloudSharp.Core.Abstractions.Persistence.Trash;
using CloudSharp.Core.Domain.TrashOperations;
using FluentResults;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Trash;

internal sealed class TrashOperationReader : ITrashOperationReader
{
    public Task<Result<TrashOperationSnapshot?>> ReadAsync(
        long spaceId, Guid operationPublicId, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    public Task<Result<TrashOperationSnapshot?>> ReadAsync(
        Guid operationPublicId, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    public Task<Result<TrashOperationSnapshot?>> FindUnfinishedAsync(
        long mountId, long targetEntryId, TrashOperationType operationType,
        CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    public Task<Result<bool>> HasEarlierUnfinishedDescendantAsync(
        TrashOperationSnapshot operation, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    public Task<Result<IReadOnlyList<TrashOperationSnapshot>>> ReadWaitingOnAsync(
        TrashOperationSnapshot operation, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    public Task<Result<FailedTrashOperationReadPage>> ReadFailedPageAsync(
        string? cursor, int limit, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();
}
