using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Infrastructure.Persistence.DbContext;
using FluentResults;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Contents;

internal sealed class ContentSearchReader(AppDbContext dbContext) : IContentSearchReader
{
    public Task<Result<ContentEntryReadPage>> ReadAsync(
        long spaceId,
        IReadOnlyCollection<long> mountIds,
        ContentSearchReadCriteria criteria,
        string? cursor,
        int limit,
        CancellationToken cancellationToken = default) =>
        ContentReadQuery.ReadSearchAsync(
            dbContext,
            spaceId,
            mountIds,
            criteria,
            cursor,
            limit,
            cancellationToken);
}
