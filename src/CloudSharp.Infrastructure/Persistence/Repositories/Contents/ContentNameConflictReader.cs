using CloudSharp.Core.Abstractions.Persistence.Contents;
using FluentResults;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Contents;

internal sealed class ContentNameConflictReader : IContentNameConflictReader
{
    public Task<Result<bool>> ExistsAsync(
        long mountId,
        long? parentFolderId,
        string normalizedName,
        long? excludedEntryId,
        CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();
}
