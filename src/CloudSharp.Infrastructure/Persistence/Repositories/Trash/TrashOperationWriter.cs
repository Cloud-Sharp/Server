using CloudSharp.Core.Abstractions.Persistence.Trash;
using FluentResults;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Trash;

internal sealed class TrashOperationWriter : ITrashOperationWriter
{
    public Task<Result<long>> AddAsync(
        TrashOperationSnapshot operation, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    public Task<Result<bool>> TryUpdateAsync(
        TrashOperationSnapshot operation,
        TrashOperationSnapshot observed,
        CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();
}
