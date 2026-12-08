using CloudSharp.Core.Abstractions.Persistence.Trash;
using CloudSharp.Core.UseCases.Contents;
using CloudSharp.Core.UseCases.Trash.Listings;
using FluentResults;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Trash;

internal sealed class TrashListReader : ITrashListReader
{
    public Task<Result<TrashListReadPage>> ReadPageAsync(
        long spaceId, long mountId, string? cursor, int limit, ContentEntryTypeFilter type, TrashListSort sort,
        bool descending, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();
}
