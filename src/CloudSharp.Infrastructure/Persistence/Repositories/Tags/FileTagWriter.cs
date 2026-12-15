using CloudSharp.Core.Abstractions.Persistence.Tags;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Tags;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Entities;
using CloudSharp.Infrastructure.Persistence.Transactions;
using Dapper;
using FluentResults;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Tags;

internal sealed class FileTagWriter(AppDbContext dbContext, DapperDbSession session) : IFileTagWriter
{
    private const string RemoveByTagSql = """
        UPDATE file_tags
        SET deleted_at = @DeletedAt
        WHERE tag_id = @TagId
          AND deleted_at IS NULL;
        """;

    private const string MergeByTagSql = """
        UPDATE file_tags AS source
        SET tag_id = CASE
                WHEN EXISTS (
                    SELECT 1
                    FROM file_tags AS target
                    WHERE target.file_id = source.file_id
                      AND target.tag_id = @TargetTagId
                      AND target.deleted_at IS NULL
                )
                THEN source.tag_id
                ELSE @TargetTagId
            END,
            deleted_at = CASE
                WHEN EXISTS (
                    SELECT 1
                    FROM file_tags AS target
                    WHERE target.file_id = source.file_id
                      AND target.tag_id = @TargetTagId
                      AND target.deleted_at IS NULL
                )
                THEN @DeletedAt
                ELSE source.deleted_at
            END
        WHERE source.tag_id = @SourceTagId
          AND source.deleted_at IS NULL;
        """;

    public Task<Result> AddAsync(FileTag link, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(link);
        cancellationToken.ThrowIfCancellationRequested();
        RequireActiveTransaction();

        dbContext.FileTags.Add(FileTagEntity.FromDomain(link));
        return Task.FromResult(Result.Ok());
    }

    public Task<Result> UpdateAsync(FileTag link, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(link);
        cancellationToken.ThrowIfCancellationRequested();

        if (link.Id <= 0)
        {
            throw new InvalidOperationException("UpdateAsync requires a file-tag link with a generated id.");
        }

        RequireActiveTransaction();

        var entity = dbContext.FileTags.Local.FirstOrDefault(tracked => tracked.Id == link.Id);
        if (entity is null)
        {
            entity = FileTagEntity.FromDomain(link);
            dbContext.FileTags.Update(entity);
        }
        else
        {
            entity.UpdateFrom(link);
        }

        return Task.FromResult(Result.Ok());
    }

    public async Task<Result> RemoveByTagAsync(
        long tagId,
        DateTimeOffset deletedAt,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (tagId <= 0)
        {
            throw new InvalidOperationException("RemoveByTagAsync requires a tag with a generated id.");
        }

        RequireActiveTransaction();
        var command = session.CreateCommand(
            RemoveByTagSql,
            new { TagId = tagId, DeletedAt = deletedAt },
            cancellationToken: cancellationToken);

        try
        {
            await session.Connection.ExecuteAsync(command);
            return Result.Ok();
        }
        catch (Exception exception) when (PostgresAvailabilityErrors.IsDependencyUnavailable(exception))
        {
            return Result.Fail(CommonError.DependencyUnavailable());
        }
    }

    public async Task<Result> MergeByTagAsync(
        long sourceTagId,
        long targetTagId,
        DateTimeOffset deletedAt,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (sourceTagId <= 0 || targetTagId <= 0)
        {
            throw new InvalidOperationException("MergeByTagAsync requires tags with generated ids.");
        }

        RequireActiveTransaction();
        var command = session.CreateCommand(
            MergeByTagSql,
            new { SourceTagId = sourceTagId, TargetTagId = targetTagId, DeletedAt = deletedAt },
            cancellationToken: cancellationToken);

        try
        {
            await session.Connection.ExecuteAsync(command);
            return Result.Ok();
        }
        catch (Exception exception) when (PostgresAvailabilityErrors.IsDependencyUnavailable(exception))
        {
            return Result.Fail(CommonError.DependencyUnavailable());
        }
    }

    private void RequireActiveTransaction()
    {
        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("File-tag changes require an active transaction.");
        }
    }
}
