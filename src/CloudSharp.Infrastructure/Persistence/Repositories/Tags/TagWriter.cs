using CloudSharp.Core.Abstractions.Persistence.Tags;
using CloudSharp.Core.Domain.Tags;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Entities;
using FluentResults;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Tags;

internal sealed class TagWriter(AppDbContext dbContext) : ITagWriter
{
    public Task<Result> AddAsync(Tag tag, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tag);
        cancellationToken.ThrowIfCancellationRequested();
        RequireActiveTransaction();

        dbContext.Tags.Add(TagEntity.FromDomain(tag));
        dbContext.Events.Capture(tag);
        return Task.FromResult(Result.Ok());
    }

    public Task<Result> UpdateAsync(Tag tag, long expectedVersion, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tag);
        cancellationToken.ThrowIfCancellationRequested();

        if (tag.Id <= 0)
        {
            throw new InvalidOperationException("UpdateAsync requires a tag with a generated id.");
        }

        RequireActiveTransaction();

        var entity = dbContext.Tags.Local.FirstOrDefault(tracked => tracked.Id == tag.Id);
        if (entity is null)
        {
            entity = TagEntity.FromDomain(tag);
            dbContext.Tags.Update(entity);
        }
        else
        {
            entity.UpdateFrom(tag);
        }

        var versionEntry = dbContext.Entry(entity).Property(tracked => tracked.Version);
        versionEntry.OriginalValue = expectedVersion;
        versionEntry.IsModified = true;

        dbContext.Events.Capture(tag);
        return Task.FromResult(Result.Ok());
    }

    private void RequireActiveTransaction()
    {
        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Tag changes require an active transaction.");
        }
    }
}
