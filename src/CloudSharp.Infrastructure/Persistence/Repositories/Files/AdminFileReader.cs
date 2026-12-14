using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Entities;
using FluentResults;
using Microsoft.EntityFrameworkCore;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Files;

internal sealed class AdminFileReader(AppDbContext dbContext) : IAdminFileReader
{
    public Task<Result<AdminFileReadSnapshot?>> FindByPublicIdAsync(
        Guid filePublicId,
        CancellationToken cancellationToken = default) =>
        dbContext.ExecuteReadAsync(
            async (context, ct) =>
            {
                var row = await (
                    from file in context.Files.AsNoTracking()
                    join entry in context.DirectoryEntries.AsNoTracking()
                        on new { file.Id, file.MountId } equals new { entry.Id, entry.MountId }
                    join mount in context.Mounts.AsNoTracking()
                        on new { file.MountId, entry.SpaceId } equals new { MountId = mount.Id, mount.SpaceId }
                    join space in context.Spaces.AsNoTracking()
                        on entry.SpaceId equals space.Id
                    from parent in context.DirectoryEntries.AsNoTracking()
                        .Where(parent => parent.MountId == file.MountId && parent.Id == entry.ParentFolderId)
                        .DefaultIfEmpty()
                    where entry.PublicId == filePublicId && entry.EntryType == DirectoryEntryType.File
                    select new
                    {
                        File = file,
                        Entry = entry,
                        SpacePublicId = space.PublicId,
                        MountPublicId = mount.PublicId,
                        ParentFolderPublicId = parent != null ? parent.PublicId : (Guid?)null,
                    })
                    .SingleOrDefaultAsync(ct);

                if (row is null)
                {
                    return null;
                }

                row.File.Entry = row.Entry;
                return new AdminFileReadSnapshot(
                    row.File.ToDomain(),
                    row.SpacePublicId,
                    row.MountPublicId,
                    row.ParentFolderPublicId);
            },
            cancellationToken);

    public Task<Result<AdminFileReadPage>> ReadAsync(
        FileScanStatus scanStatus,
        bool? released,
        string? cursor,
        int limit,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);

        KeysetCursor.Position? position = null;
        if (cursor is not null)
        {
            if (!KeysetCursor.TryRead(cursor, out var parsed) || parsed.SortValue is null)
            {
                return Task.FromResult(Result.Fail<AdminFileReadPage>(KeysetCursor.Invalid()));
            }

            position = parsed;
        }

        return dbContext.ExecuteReadAsync(
            async (context, ct) =>
            {
                var query =
                    from file in context.Files.AsNoTracking()
                    join entry in context.DirectoryEntries.AsNoTracking()
                        on new { file.Id, file.MountId } equals new { entry.Id, entry.MountId }
                    join mount in context.Mounts.AsNoTracking()
                        on new { file.MountId, entry.SpaceId } equals new { MountId = mount.Id, mount.SpaceId }
                    join space in context.Spaces.AsNoTracking()
                        on entry.SpaceId equals space.Id
                    where entry.EntryType == DirectoryEntryType.File
                          && entry.Status != ContentLifecycleStatus.Purging
                          && entry.Status != ContentLifecycleStatus.Purged
                          && space.Status != SpaceStatus.Deleting
                          && space.Status != SpaceStatus.Deleted
                          && file.ScanStatus == scanStatus
                    select new
                    {
                        FilePublicId = entry.PublicId,
                        SpacePublicId = space.PublicId,
                        MountPublicId = mount.PublicId,
                        entry.Name,
                        file.SizeBytes,
                        LifecycleStatus = entry.Status,
                        file.ScanStatus,
                        file.MalwareReleasedAt,
                        entry.CreatedAt,
                    };

                if (released == true)
                {
                    query = query.Where(row => row.MalwareReleasedAt != null);
                }
                else if (released == false)
                {
                    query = query.Where(row => row.MalwareReleasedAt == null);
                }

                if (position is { SortValue: { } createdAt, PublicId: var publicId })
                {
                    query = query.Where(row =>
                        row.CreatedAt < createdAt
                        || (row.CreatedAt == createdAt && row.FilePublicId.CompareTo(publicId) < 0));
                }

                var rows = await query
                    .OrderByDescending(row => row.CreatedAt)
                    .ThenByDescending(row => row.FilePublicId)
                    .Take(checked(limit + 1))
                    .ToArrayAsync(ct);
                var items = rows.Take(limit).Select(row => new AdminFileReadItem(
                    row.FilePublicId,
                    row.SpacePublicId,
                    row.MountPublicId,
                    row.Name,
                    row.SizeBytes,
                    row.LifecycleStatus,
                    row.ScanStatus,
                    row.MalwareReleasedAt,
                    row.CreatedAt)).ToArray();
                if (rows.Length <= limit)
                {
                    return new AdminFileReadPage(items, null);
                }

                var last = items[^1];
                return new AdminFileReadPage(items, KeysetCursor.Issue(last.FilePublicId, last.CreatedAt));
            },
            cancellationToken);
    }
}
