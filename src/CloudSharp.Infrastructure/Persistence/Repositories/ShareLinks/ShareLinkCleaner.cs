using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Infrastructure.Persistence.DbContext;
using FluentResults;
using Microsoft.EntityFrameworkCore;

namespace CloudSharp.Infrastructure.Persistence.Repositories.ShareLinks;

internal sealed class ShareLinkCleaner(AppDbContext db) : IShareLinkCleaner
{
    public async Task<Result<int>> DeleteEndedAsync(
        DateTimeOffset cutoff,
        int batchSize,
        CancellationToken cancellationToken = default)
    {
        db.RequireTransaction(cancellationToken);
        try
        {
            return await db.Database.ExecuteSqlInterpolatedAsync($"""
                WITH candidates AS (
                    SELECT id
                    FROM share_links
                    WHERE (status = 'REVOKED' AND revoked_at <= {cutoff})
                       OR (status = 'EXPIRED' AND expires_at <= {cutoff})
                    ORDER BY CASE WHEN status = 'REVOKED' THEN revoked_at ELSE expires_at END, id
                    LIMIT {batchSize}
                )
                DELETE FROM share_links AS link
                USING candidates
                WHERE link.id = candidates.id
                """, cancellationToken);
        }
        catch (Exception exception) when (PostgresAvailabilityErrors.IsDependencyUnavailable(exception))
        {
            return Result.Fail<int>(CommonError.DependencyUnavailable());
        }
    }

    public async Task<Result> DeleteForPurgedContentAsync(
        DateTimeOffset purgedAtCutoff,
        CancellationToken cancellationToken = default)
    {
        db.RequireTransaction(cancellationToken);
        try
        {
            var expired = db.DirectoryEntries.Where(entry =>
                entry.Status == ContentLifecycleStatus.Purged && entry.PurgedAt <= purgedAtCutoff);

            // 대상 열마다 나눠 지운다. 한 문장에서 두 열을 합쳐 비교하면 링크 인덱스를 쓰지 못해 전체 링크를 읽는다.
            await db.ShareLinks
                .Where(link => expired.Any(entry => entry.Id == link.FileId && entry.MountId == link.MountId))
                .ExecuteDeleteAsync(cancellationToken);
            await db.ShareLinks
                .Where(link => expired.Any(entry => entry.Id == link.FolderId && entry.MountId == link.MountId))
                .ExecuteDeleteAsync(cancellationToken);
            return Result.Ok();
        }
        catch (Exception exception) when (PostgresAvailabilityErrors.IsDependencyUnavailable(exception))
        {
            return Result.Fail(CommonError.DependencyUnavailable());
        }
    }
}
