using CloudSharp.Core.Abstractions.Persistence.Contents;
using FluentResults;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Contents;

internal sealed class ContentSearchReader : IContentSearchReader
{
    public Task<Result<ContentEntryReadPage>> ReadAsync(
        long spaceId,
        IReadOnlyCollection<long> mountIds,
        ContentSearchReadCriteria criteria,
        string? cursor,
        int limit,
        CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();
}
