using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using CloudSharp.Infrastructure.Persistence.DbContext;
using FluentResults;
using Microsoft.EntityFrameworkCore;

namespace CloudSharp.Infrastructure.Persistence.Repositories.ShareLinks;

internal sealed class ShareLinkReader(AppDbContext dbContext) : IShareLinkReader
{
    public Task<Result<ShareLinkReadSnapshot?>> ReadAsync(
        long mountId, Guid shareLinkPublicId, CancellationToken cancellationToken = default) =>
        dbContext.ExecuteReadAsync(
            async (context, ct) =>
            {
                var row = await ShareLinkReadQueries.ManagementRows(context)
                    .SingleOrDefaultAsync(
                        item => item.Link.MountId == mountId && item.Link.PublicId == shareLinkPublicId,
                        ct);
                return row is null ? null : ShareLinkReadQueries.ToSnapshot(row);
            },
            cancellationToken);
}
