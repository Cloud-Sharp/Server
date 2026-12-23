using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using CloudSharp.Core.Domain.ShareLinks;
using CloudSharp.Infrastructure.Persistence.DbContext;
using FluentResults;
using Microsoft.EntityFrameworkCore;

namespace CloudSharp.Infrastructure.Persistence.Repositories.ShareLinks;

internal sealed class ShareLinkListReader(AppDbContext dbContext) : IShareLinkListReader
{
    public Task<Result<ShareLinkReadPage>> ReadPageAsync(
        ShareLinkListCriteria criteria, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(criteria);
        cancellationToken.ThrowIfCancellationRequested();
        if (criteria.Limit is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(criteria.Limit));

        KeysetCursor.Position? position = null;
        if (criteria.Cursor is not null)
        {
            if (!KeysetCursor.TryRead(criteria.Cursor, out var parsed) || parsed.SortValue is null)
            {
                return Task.FromResult(Result.Fail<ShareLinkReadPage>(KeysetCursor.Invalid()));
            }

            position = parsed;
        }

        return dbContext.ExecuteReadAsync(async (context, ct) =>
        {
            var includeActive = criteria.Statuses.Contains(ShareLinkStatus.Active);
            var includeDisabled = criteria.Statuses.Contains(ShareLinkStatus.Disabled);
            var includeExpired = criteria.Statuses.Contains(ShareLinkStatus.Expired);
            var includeRevoked = criteria.Statuses.Contains(ShareLinkStatus.Revoked);
            var now = criteria.Now;
            var query = ShareLinkReadQueries.ManagementRows(context)
                .Where(item => item.Link.MountId == criteria.MountId
                    && (includeActive && item.Link.Status == ShareLinkStatus.Active
                            && (item.Link.ExpiresAt == null || item.Link.ExpiresAt > now)
                        || includeDisabled && item.Link.Status == ShareLinkStatus.Disabled
                            && (item.Link.ExpiresAt == null || item.Link.ExpiresAt > now)
                        || includeExpired && (item.Link.Status == ShareLinkStatus.Expired
                            || (item.Link.Status == ShareLinkStatus.Active
                                || item.Link.Status == ShareLinkStatus.Disabled)
                            && item.Link.ExpiresAt <= now)
                        || includeRevoked && item.Link.Status == ShareLinkStatus.Revoked));

            if (criteria.TargetPublicId is { } targetPublicId)
            {
                query = query.Where(item => item.TargetPublicId == targetPublicId);
            }

            if (criteria.CreatedByUserId is { } createdByUserId)
            {
                query = query.Where(item => item.Link.CreatedByUserId == createdByUserId);
            }

            if (position is { SortValue: { } createdAt, PublicId: var publicId })
            {
                query = criteria.Descending
                    ? query.Where(item => item.Link.CreatedAt < createdAt
                        || item.Link.CreatedAt == createdAt && item.Link.PublicId.CompareTo(publicId) < 0)
                    : query.Where(item => item.Link.CreatedAt > createdAt
                        || item.Link.CreatedAt == createdAt && item.Link.PublicId.CompareTo(publicId) > 0);
            }

            var ordered = criteria.Descending
                ? query.OrderByDescending(item => item.Link.CreatedAt)
                    .ThenByDescending(item => item.Link.PublicId)
                : query.OrderBy(item => item.Link.CreatedAt)
                    .ThenBy(item => item.Link.PublicId);
            var rows = await ordered.Take(checked(criteria.Limit + 1)).ToArrayAsync(ct);
            var items = rows.Take(criteria.Limit).Select(ShareLinkReadQueries.ToSnapshot).ToArray();
            if (rows.Length <= criteria.Limit)
            {
                return new ShareLinkReadPage(items, null);
            }

            var last = items[^1].Link;
            return new ShareLinkReadPage(items, KeysetCursor.Issue(last.PublicId, last.CreatedAt));
        }, cancellationToken);
    }
}
