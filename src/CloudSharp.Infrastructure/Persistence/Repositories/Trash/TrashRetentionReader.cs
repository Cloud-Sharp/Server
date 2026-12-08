using CloudSharp.Core.Abstractions.Persistence.Trash;
using FluentResults;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Trash;

internal sealed class TrashRetentionReader : ITrashRetentionReader
{
    public Task<Result<IReadOnlyList<TrashRetentionCandidate>>> ReadExpiredAsync(
        DateTimeOffset trashedAtCutoff, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();
}
