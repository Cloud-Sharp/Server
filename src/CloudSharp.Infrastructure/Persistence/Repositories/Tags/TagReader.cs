using CloudSharp.Core.Abstractions.Persistence.Tags;
using CloudSharp.Core.Domain.Tags;
using CloudSharp.Infrastructure.Persistence.DbContext;
using FluentResults;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Tags;

internal sealed class TagReader(AppDbContext dbContext) : ITagReader
{
    private const string ReadForUpdateSql = """
        SELECT *
        FROM tags
        WHERE space_id = @space_id
          AND public_id = ANY(@public_ids)
        ORDER BY id
        FOR NO KEY UPDATE
        """;

    private const string ReadActiveForShareSql = """
        SELECT *
        FROM tags
        WHERE space_id = @space_id
          AND public_id = ANY(@public_ids)
          AND status = 'ACTIVE'
        ORDER BY id
        FOR SHARE
        """;

    public Task<Result<Tag?>> ReadAsync(
        long spaceId,
        Guid tagPublicId,
        CancellationToken cancellationToken = default) =>
        dbContext.ExecuteReadAsync(
            async (context, ct) =>
            {
                var entity = await context.Tags.AsNoTracking()
                    .SingleOrDefaultAsync(tag => tag.SpaceId == spaceId && tag.PublicId == tagPublicId, ct);
                return entity?.ToDomain();
            },
            cancellationToken);

    public Task<Result<IReadOnlyList<Tag>>> ReadForUpdateAsync(
        long spaceId,
        IReadOnlyCollection<Guid> tagPublicIds,
        CancellationToken cancellationToken = default) =>
        ReadLockedAsync(ReadForUpdateSql, spaceId, tagPublicIds, cancellationToken);

    public Task<Result<IReadOnlyList<Tag>>> ReadActiveForShareAsync(
        long spaceId,
        IReadOnlyCollection<Guid> tagPublicIds,
        CancellationToken cancellationToken = default) =>
        ReadLockedAsync(ReadActiveForShareSql, spaceId, tagPublicIds, cancellationToken);

    private Task<Result<IReadOnlyList<Tag>>> ReadLockedAsync(
        string sql,
        long spaceId,
        IReadOnlyCollection<Guid> tagPublicIds,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(tagPublicIds);

        return dbContext.ExecuteReadAsync<AppDbContext, IReadOnlyList<Tag>>(
            async (context, ct) =>
            {
                if (context.Database.CurrentTransaction is null)
                {
                    throw new InvalidOperationException("Tag locking reads require an active transaction.");
                }

                var publicIds = tagPublicIds.ToArray();
                if (publicIds.Length == 0)
                {
                    return Array.Empty<Tag>();
                }

                object[] parameters =
                [
                    new NpgsqlParameter<long>("space_id", spaceId),
                    new NpgsqlParameter<Guid[]>("public_ids", publicIds)
                    {
                        NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Uuid,
                    },
                ];
                var rows = await context.Tags
                    .FromSqlRaw(sql, parameters)
                    .AsNoTracking()
                    .ToArrayAsync(ct);
                return rows.Select(row => row.ToDomain()).ToArray();
            },
            cancellationToken);
    }
}
