using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Infrastructure.Persistence.DbContext;
using FluentResults;
using Microsoft.EntityFrameworkCore;

namespace CloudSharp.Infrastructure.Persistence.Repositories.ShareLinks;

internal sealed class ShareLinkDownloadCounter(AppDbContext db) : IShareLinkDownloadCounter
{
    public async Task<Result> IncrementAttemptAsync(long shareLinkId, CancellationToken cancellationToken = default)
    {
        try
        {
            await db.ShareLinks
                .Where(link => link.Id == shareLinkId)
                .ExecuteUpdateAsync(set => set.SetProperty(
                    link => link.DownloadAttemptCount,
                    link => link.DownloadAttemptCount + 1), cancellationToken);
            return Result.Ok();
        }
        catch (Exception exception) when (PostgresAvailabilityErrors.IsDependencyUnavailable(exception))
        {
            return Result.Fail(CommonError.DependencyUnavailable());
        }
    }

    public async Task<Result<bool>> TryIncrementCompletedAsync(long shareLinkId, CancellationToken cancellationToken = default)
    {
        try
        {
            var affected = await db.ShareLinks
                .Where(link => link.Id == shareLinkId
                    && link.DownloadCompletedCount < link.DownloadAttemptCount
                    && (link.MaxDownloadCount == null || link.DownloadCompletedCount < link.MaxDownloadCount))
                .ExecuteUpdateAsync(set => set.SetProperty(
                    link => link.DownloadCompletedCount,
                    link => link.DownloadCompletedCount + 1), cancellationToken);
            return affected == 1;
        }
        catch (Exception exception) when (PostgresAvailabilityErrors.IsDependencyUnavailable(exception))
        {
            return Result.Fail<bool>(CommonError.DependencyUnavailable());
        }
    }

    public async Task<Result> TouchAccessAsync(
        long shareLinkId,
        DateTimeOffset accessedAt,
        CancellationToken cancellationToken = default)
    {
        var staleBefore = accessedAt.AddMinutes(-5);
        try
        {
            await db.ShareLinks
                .Where(link => link.Id == shareLinkId
                    && link.CreatedAt <= accessedAt
                    && (link.LastAccessedAt == null || link.LastAccessedAt <= staleBefore))
                .ExecuteUpdateAsync(set => set.SetProperty(
                    link => link.LastAccessedAt,
                    accessedAt), cancellationToken);
            return Result.Ok();
        }
        catch (Exception exception) when (PostgresAvailabilityErrors.IsDependencyUnavailable(exception))
        {
            return Result.Fail(CommonError.DependencyUnavailable());
        }
    }
}
