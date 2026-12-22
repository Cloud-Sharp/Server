using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Entities;
using FluentResults;
using Microsoft.EntityFrameworkCore;
using File = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Files;

internal sealed class FileWriter(AppDbContext dbContext) : IFileWriter
{
    public Task<Result> UpdateAsync(
        File file,
        long expectedVersion,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(file);
        cancellationToken.ThrowIfCancellationRequested();

        if (file.Id <= 0)
        {
            throw new InvalidOperationException("UpdateAsync requires a file with a generated id.");
        }

        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("File changes require an active transaction.");
        }

        var entry = dbContext.DirectoryEntries.Local.FirstOrDefault(tracked => tracked.Id == file.Id);
        var storage = dbContext.Files.Local.FirstOrDefault(tracked => tracked.Id == file.Id);
        if ((entry is not null && entry.MountId != file.MountId)
            || (storage is not null && storage.MountId != file.MountId))
        {
            throw new ArgumentException("The file belongs to a different Mount.", nameof(file));
        }

        var mapped = entry is null || storage is null ? FileEntity.FromDomain(file) : null;
        var entryWasTracked = entry is not null;
        entry ??= mapped!.Entry;
        var storageWasTracked = storage is not null;
        storage ??= mapped!;
        storage.Entry = entry;

        if (!entryWasTracked)
        {
            dbContext.Entry(entry).State = EntityState.Unchanged;
        }

        if (!storageWasTracked)
        {
            dbContext.Entry(storage).State = EntityState.Unchanged;
        }

        storage.UpdateFrom(file);

        var entryEntry = dbContext.Entry(entry);
        if (!entryWasTracked)
        {
            entryEntry.State = EntityState.Modified;
        }

        var versionEntry = entryEntry.Property(tracked => tracked.Version);
        versionEntry.OriginalValue = expectedVersion;
        versionEntry.IsModified = true;

        if (!storageWasTracked)
        {
            var storageEntry = dbContext.Entry(storage);
            storageEntry.Property(tracked => tracked.ScanStatus).IsModified = true;
            storageEntry.Property(tracked => tracked.MalwareReleasedAt).IsModified = true;
        }

        dbContext.Events.Capture(file);
        return Task.FromResult(Result.Ok());
    }
}
