using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Infrastructure.Persistence.DbContext;
using FluentResults;
using Microsoft.EntityFrameworkCore;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Folders;

internal sealed class FolderReader(AppDbContext dbContext) : IFolderReader
{
    public Task<Result<FolderReadSnapshot?>> ReadAsync(
        long mountId,
        Guid folderPublicId,
        CancellationToken cancellationToken = default) =>
        dbContext.ExecuteReadAsync(
            async (context, ct) =>
            {
                var row = await (
                    from folder in context.Folders.AsNoTracking()
                    join entry in context.DirectoryEntries.AsNoTracking()
                        on new { folder.Id, folder.MountId } equals new { entry.Id, entry.MountId }
                    from parent in context.DirectoryEntries.AsNoTracking()
                        .Where(parent => parent.MountId == folder.MountId && parent.Id == entry.ParentFolderId)
                        .DefaultIfEmpty()
                    where folder.MountId == mountId && entry.PublicId == folderPublicId
                    select new
                    {
                        Folder = folder,
                        Entry = entry,
                        ParentFolderPublicId = parent != null ? parent.PublicId : (Guid?)null,
                    })
                    .SingleOrDefaultAsync(ct);

                if (row is null)
                {
                    return null;
                }

                row.Folder.Entry = row.Entry;
                return new FolderReadSnapshot(row.Folder.ToDomain(), row.ParentFolderPublicId);
            },
            cancellationToken);
}
