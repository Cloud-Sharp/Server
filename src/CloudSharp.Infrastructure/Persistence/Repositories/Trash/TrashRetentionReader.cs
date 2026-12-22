using CloudSharp.Core.Abstractions.Persistence.Trash;
using CloudSharp.Core.UseCases.Contents.Dtos;
using CloudSharp.Core.UseCases.Trash;
using CloudSharp.Infrastructure.Persistence.DbContext;
using FluentResults;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Trash;

internal sealed class TrashRetentionReader(AppDbContext db, int batchSize) : ITrashRetentionReader
{
    public Task<Result<IReadOnlyList<TrashRetentionCandidate>>> ReadExpiredAsync(
        DateTimeOffset trashedAtCutoff, CancellationToken cancellationToken = default) =>
        db.ExecuteReadAsync<AppDbContext, IReadOnlyList<TrashRetentionCandidate>>(async (context, ct) =>
        {
            var rows = await context.Database.SqlQueryRaw<Row>($"""
                SELECT root.space_id AS "SpaceId", root.mount_id AS "MountId",
                       root.public_id AS "PublicId", root.entry_type::text AS "EntryType"
                FROM {TrashRootQuery.EligibleRoots}
                JOIN spaces AS space ON space.id = root.space_id
                WHERE root.trashed_at <= @cutoff
                  AND space.status NOT IN ('DELETING'::space_status_t, 'DELETED'::space_status_t)
                ORDER BY root.trashed_at ASC, root.id ASC
                LIMIT @batch_size
                """,
                new NpgsqlParameter("cutoff", NpgsqlDbType.TimestampTz) { Value = trashedAtCutoff },
                new NpgsqlParameter<int>("batch_size", batchSize))
                .ToArrayAsync(ct);
            return rows.Select(row => new TrashRetentionCandidate(
                row.SpaceId,
                row.MountId,
                new TrashTarget(ParseEntryType(row.EntryType), row.PublicId))).ToArray();
        }, cancellationToken);

    private static ContentEntryType ParseEntryType(string label) => label switch
    {
        "FOLDER" => ContentEntryType.Folder,
        "FILE" => ContentEntryType.File,
        _ => throw new InvalidOperationException($"Unknown directory entry type '{label}'."),
    };

    private sealed class Row
    {
        public long SpaceId { get; set; }
        public long MountId { get; set; }
        public Guid PublicId { get; set; }
        public string EntryType { get; set; } = null!;
    }
}
