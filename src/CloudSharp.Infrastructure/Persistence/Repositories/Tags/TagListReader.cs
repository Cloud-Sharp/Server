using CloudSharp.Core.Abstractions.Persistence.Tags;
using CloudSharp.Core.UseCases.Tags.Listings;
using FluentResults;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Tags;

internal sealed class TagListReader : ITagListReader
{
    public Task<Result<TagReadPage>> ReadPageAsync(
        long spaceId,
        string? cursor,
        int limit,
        TagListSort sort,
        bool descending,
        CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();
}
