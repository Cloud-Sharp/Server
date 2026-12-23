using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using CloudSharp.Core.Domain.Common.Event;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace CloudSharp.Infrastructure.Persistence.Repositories.ShareLinks;

internal static class ShareLinkReadQueries
{
    /// <summary>고른 링크에 대상, 생성자와 Location을 붙인다. 정렬은 보장하지 않으므로 호출자가 다시 정한다.</summary>
    public static IQueryable<ShareLinkReadRow> ManagementRows(AppDbContext context, IQueryable<ShareLinkEntity> links) =>
        (from link in links
         join target in context.DirectoryEntries
             on new { Id = link.FileId ?? link.FolderId, link.MountId }
             equals new { Id = (long?)target.Id, target.MountId }
         join creator in context.Users on link.CreatedByUserId equals creator.Id
         join mount in context.Mounts
             on new { link.MountId, link.SpaceId }
             equals new { MountId = mount.Id, mount.SpaceId }
         join space in context.Spaces on mount.SpaceId equals space.Id
         select new ShareLinkReadRow
         {
             Link = link,
             TargetPublicId = target.PublicId,
             TargetName = target.Name,
             TargetStatus = target.Status,
             CreatedByPublicId = creator.PublicId,
             CreatedByDisplayName = creator.DisplayName,
             SpacePublicId = space.PublicId,
             MountPublicId = mount.PublicId,
         }).AsNoTracking();

    public static ShareLinkReadSnapshot ToSnapshot(ShareLinkReadRow row) =>
        new(
            row.Link.ToDomain(new ContentLocation(row.SpacePublicId, row.MountPublicId)),
            new ShareLinkTargetSnapshot(row.TargetPublicId, row.TargetName, row.TargetStatus),
            row.CreatedByPublicId,
            row.CreatedByDisplayName);

    internal sealed class ShareLinkReadRow
    {
        public ShareLinkEntity Link { get; set; } = null!;
        public Guid TargetPublicId { get; set; }
        public string TargetName { get; set; } = null!;
        public ContentLifecycleStatus TargetStatus { get; set; }
        public Guid CreatedByPublicId { get; set; }
        public string? CreatedByDisplayName { get; set; }
        public Guid SpacePublicId { get; set; }
        public Guid MountPublicId { get; set; }
    }
}
