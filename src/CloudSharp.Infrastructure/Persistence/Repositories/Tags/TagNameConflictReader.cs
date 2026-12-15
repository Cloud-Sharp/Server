using CloudSharp.Core.Abstractions.Persistence.Tags;
using CloudSharp.Core.Domain.Tags;
using CloudSharp.Infrastructure.Persistence.DbContext;
using FluentResults;
using Microsoft.EntityFrameworkCore;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Tags;

internal sealed class TagNameConflictReader(AppDbContext dbContext) : ITagNameConflictReader
{
    public Task<Result<bool>> ExistsAsync(
        long spaceId,
        string normalizedName,
        long? excludedTagId,
        CancellationToken cancellationToken = default) =>
        dbContext.ExecuteReadAsync(
            (context, ct) => context.Tags.AsNoTracking().AnyAsync(
                tag => tag.SpaceId == spaceId
                    && tag.Status == TagStatus.Active
                    && tag.NormalizedName == normalizedName
                    && (excludedTagId == null || tag.Id != excludedTagId.Value),
                ct),
            cancellationToken);
}
