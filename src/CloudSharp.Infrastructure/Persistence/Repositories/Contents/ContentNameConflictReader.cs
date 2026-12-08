using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Infrastructure.Persistence.DbContext;
using FluentResults;
using Microsoft.EntityFrameworkCore;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Contents;

internal sealed class ContentNameConflictReader(AppDbContext dbContext) : IContentNameConflictReader
{
    public Task<Result<bool>> ExistsAsync(
        long mountId,
        long? parentFolderId,
        string normalizedName,
        long? excludedEntryId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(normalizedName);

        return dbContext.ExecuteReadAsync(
            async (context, ct) => await context.DirectoryEntries
                .AsNoTracking()
                .AnyAsync(
                    entry => entry.MountId == mountId
                        && entry.ParentFolderId == parentFolderId
                        && entry.NormalizedName == normalizedName
                        && (entry.Status == ContentLifecycleStatus.Active
                            || entry.Status == ContentLifecycleStatus.Trashing
                            || entry.Status == ContentLifecycleStatus.Restoring)
                        && (!excludedEntryId.HasValue || entry.Id != excludedEntryId.Value),
                    ct),
            cancellationToken);
    }
}
