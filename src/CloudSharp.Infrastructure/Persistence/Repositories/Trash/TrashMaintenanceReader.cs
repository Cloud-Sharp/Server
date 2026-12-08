using CloudSharp.Core.Abstractions.Persistence.Trash;
using FluentResults;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Trash;

internal sealed class TrashMaintenanceReader : ITrashMaintenanceReader
{
    public Task<Result<IReadOnlyList<TrashOperationSnapshot>>> ReadDueAsync(
        DateTimeOffset now, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();
}
