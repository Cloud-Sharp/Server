using CloudSharp.Core.Abstractions.Persistence.Trash;
using CloudSharp.Core.Domain.Common.Event;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Trash;

internal static class TrashOperationProjection
{
    /// <summary>작업 행에 이벤트가 쓰는 공개 ID를 붙여 독립 snapshot으로 읽는다.</summary>
    internal static async Task<TrashOperationSnapshot[]> ReadSnapshotsAsync(
        this AppDbContext context, IQueryable<TrashOperationEntity> source, CancellationToken ct)
    {
        var rows = await (
            from operation in source.AsNoTracking()
            join target in context.DirectoryEntries on operation.FileId ?? operation.FolderId equals target.Id
            join mount in context.Mounts on operation.MountId equals mount.Id
            join space in context.Spaces on operation.SpaceId equals space.Id
            from requester in context.Users.Where(x => x.Id == operation.RequestedByUserId).DefaultIfEmpty()
            select new
            {
                Operation = operation, Target = target.PublicId, Space = space.PublicId, Mount = mount.PublicId,
                Requester = requester == null ? (Guid?)null : requester.PublicId,
            }).ToListAsync(ct);
        return rows.Select(row => TrashOperationSnapshot.FromDomain(row.Operation.ToDomain(
            row.Target, new ContentLocation(row.Space, row.Mount), row.Requester))).ToArray();
    }
}
