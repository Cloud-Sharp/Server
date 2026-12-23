using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using CloudSharp.Core.Domain.Common.Event;
using CloudSharp.Core.Domain.ShareLinks;
using CloudSharp.Infrastructure.Persistence.DbContext;
using FluentResults;
using Microsoft.EntityFrameworkCore;

namespace CloudSharp.Infrastructure.Persistence.Repositories.ShareLinks;

internal sealed class ShareLinkMaintenanceReader(AppDbContext dbContext) : IShareLinkMaintenanceReader
{
    public Task<Result<IReadOnlyList<ShareLink>>> ReadDueAsync(
        DateTimeOffset now, int batchSize, CancellationToken cancellationToken = default) =>
        dbContext.ExecuteReadAsync<AppDbContext, IReadOnlyList<ShareLink>>(async (context, ct) =>
        {
            var rows = await (from link in context.ShareLinks
                    join space in context.Spaces on link.SpaceId equals space.Id
                    join mount in context.Mounts
                        on new { link.MountId, link.SpaceId }
                        equals new { MountId = mount.Id, mount.SpaceId }
                    where (link.Status == ShareLinkStatus.Active || link.Status == ShareLinkStatus.Disabled)
                        && link.ExpiresAt != null
                        && link.ExpiresAt <= now
                    orderby link.ExpiresAt, link.Id
                    select new
                    {
                        Link = link,
                        SpacePublicId = space.PublicId,
                        MountPublicId = mount.PublicId,
                    })
                .AsNoTracking()
                .Take(batchSize)
                .ToArrayAsync(ct);
            return rows.Select(row => row.Link.ToDomain(
                new ContentLocation(row.SpacePublicId, row.MountPublicId))).ToArray();
        }, cancellationToken);
}
