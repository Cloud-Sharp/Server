using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Entities;
using FluentResults;
using Microsoft.EntityFrameworkCore;
using File = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Files;

internal sealed class FileReader(AppDbContext dbContext) : IFileReader
{
    public Task<Result<FileReadSnapshot?>> ReadAsync(
        long mountId,
        Guid filePublicId,
        CancellationToken cancellationToken = default) =>
        dbContext.ExecuteReadAsync(
            async (context, ct) =>
            {
                var row = await (
                    from file in context.Files.AsNoTracking()
                    join entry in context.DirectoryEntries.AsNoTracking()
                        on new { file.Id, file.MountId } equals new { entry.Id, entry.MountId }
                    from parent in context.DirectoryEntries.AsNoTracking()
                        .Where(parent => parent.MountId == file.MountId && parent.Id == entry.ParentFolderId)
                        .DefaultIfEmpty()
                    where file.MountId == mountId
                          && entry.PublicId == filePublicId
                          && entry.EntryType == DirectoryEntryType.File
                    select new
                    {
                        File = file,
                        Entry = entry,
                        ParentFolderPublicId = parent != null ? parent.PublicId : (Guid?)null,
                    })
                    .SingleOrDefaultAsync(ct);

                if (row is null)
                {
                    return null;
                }

                row.File.Entry = row.Entry;
                return new FileReadSnapshot(row.File.ToDomain(), row.ParentFolderPublicId);
            },
            cancellationToken);

    public Task<Result<File?>> FindByIdAsync(
        long fileId,
        CancellationToken cancellationToken = default) =>
        dbContext.ExecuteReadAsync(
            async (context, ct) =>
            {
                var row = await (
                    from file in context.Files.AsNoTracking()
                    join entry in context.DirectoryEntries.AsNoTracking()
                        on new { file.Id, file.MountId } equals new { entry.Id, entry.MountId }
                    where file.Id == fileId && entry.EntryType == DirectoryEntryType.File
                    select new { File = file, Entry = entry })
                    .SingleOrDefaultAsync(ct);

                if (row is null)
                {
                    return null;
                }

                row.File.Entry = row.Entry;
                return row.File.ToDomain();
            },
            cancellationToken);
}
