using CloudSharp.Core.Abstractions.Persistence.FileAnalyses;
using CloudSharp.Core.Domain.Tags;
using CloudSharp.Infrastructure.Persistence.DbContext;
using FluentResults;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CloudSharp.Infrastructure.Persistence.Repositories.FileAnalyses;

internal sealed class FileAnalysisAutoTagReader(AppDbContext dbContext) : IFileAnalysisAutoTagReader
{
    private const string FindByKeyForShareSql = """
        SELECT *
        FROM tags
        WHERE space_id = @space_id
          AND auto_tag_key = @auto_tag_key
        ORDER BY id
        FOR SHARE
        """;

    private const string FindActiveByNameForUpdateSql = """
        SELECT *
        FROM tags
        WHERE space_id = @space_id
          AND normalized_name = @normalized_name
          AND status = 'ACTIVE'
        ORDER BY id
        FOR NO KEY UPDATE
        """;

    public Task<Result<Tag?>> FindByKeyForShareAsync(
        long spaceId,
        string autoTagKey,
        CancellationToken cancellationToken = default) =>
        FindSingleLockedAsync(
            FindByKeyForShareSql,
            spaceId,
            new NpgsqlParameter<string>("auto_tag_key", autoTagKey),
            cancellationToken);

    public Task<Result<Tag?>> FindActiveByNameForUpdateAsync(
        long spaceId,
        string normalizedName,
        CancellationToken cancellationToken = default) =>
        FindSingleLockedAsync(
            FindActiveByNameForUpdateSql,
            spaceId,
            new NpgsqlParameter<string>("normalized_name", normalizedName),
            cancellationToken);

    private Task<Result<Tag?>> FindSingleLockedAsync(
        string sql,
        long spaceId,
        NpgsqlParameter<string> lookupParameter,
        CancellationToken cancellationToken) =>
        dbContext.ExecuteReadAsync(
            async (context, ct) =>
            {
                if (context.Database.CurrentTransaction is null)
                {
                    throw new InvalidOperationException("Automatic tag locking reads require an active transaction.");
                }

                var rows = await context.Tags
                    .FromSqlRaw(
                        sql,
                        new NpgsqlParameter<long>("space_id", spaceId),
                        lookupParameter)
                    .AsNoTracking()
                    .ToArrayAsync(ct);
                return rows.FirstOrDefault()?.ToDomain();
            },
            cancellationToken);
}
