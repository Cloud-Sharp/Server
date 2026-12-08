using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.UseCases.Contents;
using CloudSharp.Core.UseCases.Contents.Listings;
using FluentResults;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Contents;

internal sealed class ActiveContentChildrenReader : IActiveContentChildrenReader
{
    public Task<Result<ContentEntryReadPage>> ReadActiveAsync(
        long spaceId,
        long mountId,
        long parentFolderId,
        string? cursor,
        int limit,
        ContentEntryTypeFilter type,
        ContentChildrenSort sort,
        bool descending,
        CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();
}
