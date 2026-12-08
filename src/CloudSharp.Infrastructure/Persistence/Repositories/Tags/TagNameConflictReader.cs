using CloudSharp.Core.Abstractions.Persistence.Tags;
using FluentResults;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Tags;

internal sealed class TagNameConflictReader : ITagNameConflictReader
{
    public Task<Result<bool>> ExistsAsync(
        long spaceId,
        string normalizedName,
        long? excludedTagId,
        CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();
}
