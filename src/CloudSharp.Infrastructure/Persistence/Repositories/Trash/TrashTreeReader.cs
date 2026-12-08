using CloudSharp.Core.Abstractions.Persistence.Trash;
using FluentResults;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Trash;

internal sealed class TrashTreeReader : ITrashTreeReader
{
    public Task<Result<TrashTreeBatch>> ReadBatchAsync(
        TrashOperationSnapshot operation, long? originalTrashOperationId,
        CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();
}
