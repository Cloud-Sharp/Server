using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Domain.Folders;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Entities;
using FluentResults;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Folders;

internal sealed class FolderWriter(AppDbContext dbContext) : IFolderWriter
{
    public Task<Result> AddAsync(Folder folder, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(folder);
        cancellationToken.ThrowIfCancellationRequested();
        RequireActiveTransaction();

        dbContext.Folders.Add(FolderEntity.FromDomain(folder));
        dbContext.Events.Capture(folder);
        return Task.FromResult(Result.Ok());
    }

    public Task<Result> UpdateAsync(
        Folder folder,
        long expectedVersion,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(folder);
        cancellationToken.ThrowIfCancellationRequested();

        if (folder.Id <= 0)
        {
            throw new InvalidOperationException("UpdateAsync requires a folder with a generated id.");
        }

        RequireActiveTransaction();

        var entry = dbContext.DirectoryEntries.Local.FirstOrDefault(tracked => tracked.Id == folder.Id);
        if (entry is null)
        {
            entry = FolderEntity.FromDomain(folder).Entry;
            dbContext.DirectoryEntries.Update(entry);
        }
        else
        {
            FolderEntity.UpdateEntryFrom(entry, folder);
        }

        var versionEntry = dbContext.Entry(entry).Property(tracked => tracked.Version);
        versionEntry.OriginalValue = expectedVersion;
        versionEntry.IsModified = true;

        dbContext.Events.Capture(folder);
        return Task.FromResult(Result.Ok());
    }

    private void RequireActiveTransaction()
    {
        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Folder changes require an active transaction.");
        }
    }
}
