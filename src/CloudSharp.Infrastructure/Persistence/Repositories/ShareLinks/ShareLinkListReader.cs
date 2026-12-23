using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using CloudSharp.Core.Domain.ShareLinks;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Entities;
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
            var take = checked(criteria.Limit + 1);
            var links = FilteredLinks(context, criteria, position);
            // 상태마다 목록 인덱스 순서로 한 페이지씩 읽어 합치고, 페이지를 자른 뒤에 표시 열을 조인한다.
            // 상태 조건을 OR로 묶거나 먼저 조인하면 Mount의 링크를 모두 읽고 정렬한다(Share Link Repository 기본값 2).
            var page = Order(
                    ByEffectiveStatus(links, criteria)
                        .Select(branch => Order(branch, criteria.Descending).Take(take))
                        .Aggregate(Queryable.Concat),
                    criteria.Descending)
                .Take(take);
            var items = ShareLinkReadQueries.ManagementRows(context, page);
            var rows = await (criteria.Descending
                    ? items.OrderByDescending(item => item.Link.CreatedAt).ThenByDescending(item => item.Link.PublicId)
                    : items.OrderBy(item => item.Link.CreatedAt).ThenBy(item => item.Link.PublicId))
                .ToArrayAsync(ct);
            var snapshots = rows.Take(criteria.Limit).Select(ShareLinkReadQueries.ToSnapshot).ToArray();
            if (rows.Length <= criteria.Limit)
            {
                return new ShareLinkReadPage(snapshots, null);
            }

            var last = snapshots[^1].Link;
            return new ShareLinkReadPage(snapshots, KeysetCursor.Issue(last.PublicId, last.CreatedAt));
        }, cancellationToken);
    }

    private static IQueryable<ShareLinkEntity> FilteredLinks(
        AppDbContext context, ShareLinkListCriteria criteria, KeysetCursor.Position? position)
    {
        var mountId = criteria.MountId;
        var links = context.ShareLinks.Where(link => link.MountId == mountId);

        if (criteria.TargetPublicId is { } targetPublicId)
        {
            // 대상이 없으면 0이 되어 어떤 링크와도 맞지 않는다. null로 비교하면 반대 유형의 링크가 모두 맞는다.
            links = links.Where(link =>
                link.FileId == context.DirectoryEntries
                    .Where(entry => entry.MountId == mountId && entry.PublicId == targetPublicId)
                    .Select(entry => entry.Id).FirstOrDefault()
                || link.FolderId == context.DirectoryEntries
                    .Where(entry => entry.MountId == mountId && entry.PublicId == targetPublicId)
                    .Select(entry => entry.Id).FirstOrDefault());
        }

        if (criteria.CreatedByUserId is { } createdByUserId)
        {
            links = links.Where(link => link.CreatedByUserId == createdByUserId);
        }

        // 행 값 비교는 인덱스 범위 조건이 되어 cursor 앞의 행을 읽지 않는다.
        if (position is { SortValue: { } createdAt, PublicId: var publicId })
        {
            links = criteria.Descending
                ? links.Where(link => EF.Functions.LessThan(
                    ValueTuple.Create(link.CreatedAt, link.PublicId), ValueTuple.Create(createdAt, publicId)))
                : links.Where(link => EF.Functions.GreaterThan(
                    ValueTuple.Create(link.CreatedAt, link.PublicId), ValueTuple.Create(createdAt, publicId)));
        }

        return links;
    }

    /// <summary>요청한 유효 상태를 서로 겹치지 않는 조회로 나눈다. Core가 빈 상태 집합을 막으므로 하나 이상이다.</summary>
    private static IEnumerable<IQueryable<ShareLinkEntity>> ByEffectiveStatus(
        IQueryable<ShareLinkEntity> links, ShareLinkListCriteria criteria)
    {
        var now = criteria.Now;
        foreach (var status in criteria.Statuses.Distinct())
        {
            switch (status)
            {
                case ShareLinkStatus.Active or ShareLinkStatus.Disabled:
                    yield return links.Where(link => link.Status == status
                        && (link.ExpiresAt == null || link.ExpiresAt > now));
                    break;
                case ShareLinkStatus.Expired:
                    yield return links.Where(link => link.Status == ShareLinkStatus.Expired);
                    yield return links.Where(link =>
                        (link.Status == ShareLinkStatus.Active || link.Status == ShareLinkStatus.Disabled)
                        && link.ExpiresAt <= now);
                    break;
                case ShareLinkStatus.Revoked:
                    yield return links.Where(link => link.Status == ShareLinkStatus.Revoked);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(criteria), status, "The share link status is not defined.");
            }
        }
    }

    private static IQueryable<ShareLinkEntity> Order(IQueryable<ShareLinkEntity> links, bool descending) =>
        descending
            ? links.OrderByDescending(link => link.CreatedAt).ThenByDescending(link => link.PublicId)
            : links.OrderBy(link => link.CreatedAt).ThenBy(link => link.PublicId);
}
