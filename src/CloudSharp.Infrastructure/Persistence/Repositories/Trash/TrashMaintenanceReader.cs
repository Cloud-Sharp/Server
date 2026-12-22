using CloudSharp.Core.Abstractions.Persistence.Trash;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Common.Event;
using CloudSharp.Core.Domain.TrashOperations;
using CloudSharp.Core.UseCases.Trash.Recoveries;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Entities;
using FluentResults;
using Microsoft.EntityFrameworkCore;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Trash;

internal sealed class TrashMaintenanceReader(AppDbContext db, TrashRecoverySettings settings) : ITrashMaintenanceReader
{
    public Task<Result<TrashOperationSnapshot?>> ReadForUpdateAsync(
        Guid operationPublicId, CancellationToken cancellationToken = default)
    {
        db.RequireTransaction(cancellationToken);
        return db.ExecuteReadAsync(async (context, ct) =>
        {
            var locked = context.TrashOperations.FromSql(
                $"SELECT * FROM trash_operations WHERE public_id = {operationPublicId} FOR NO KEY UPDATE");
            return (await ReadAsync(context, locked, ct)).SingleOrDefault();
        }, cancellationToken);
    }

    public Task<Result<IReadOnlyList<TrashOperationSnapshot>>> ReadDueAsync(
        DateTimeOffset now, CancellationToken cancellationToken = default) =>
        db.ExecuteReadAsync<AppDbContext, IReadOnlyList<TrashOperationSnapshot>>(async (context, ct) =>
        {
            var pendingBefore = now - settings.PendingDelay;
            var failedBefore = now - settings.InitialBackoff;
            var candidates = context.TrashOperations.Where(x =>
                x.Status == TrashOperationStatus.Processing && x.LeaseExpiresAt <= now
                || x.Status == TrashOperationStatus.Pending && x.UpdatedAt <= pendingBefore
                || x.Status == TrashOperationStatus.Failed && x.LastErrorCode != ErrorCodes.Trash.RetryExhausted
                    && x.Attempt < settings.MaxAttempts && x.CompletedAt <= failedBefore)
                .OrderBy(x => x.UpdatedAt).ThenBy(x => x.Id);
            var rows = await ReadAsync(context, candidates, ct);
            return rows.Where(x => settings.IsDue(x, now)).ToArray();
        }, cancellationToken);

    private static async Task<TrashOperationSnapshot[]> ReadAsync(
        AppDbContext context, IQueryable<TrashOperationEntity> source, CancellationToken ct)
    {
        var rows = await (
            from operation in source.AsNoTracking()
            join target in context.DirectoryEntries on operation.FileId ?? operation.FolderId equals target.Id
            join mount in context.Mounts on operation.MountId equals mount.Id
            join space in context.Spaces on operation.SpaceId equals space.Id
            from requester in context.Users.Where(x => x.Id == operation.RequestedByUserId).DefaultIfEmpty()
            select new
            {
                Operation = operation, Target = target.PublicId, Space = space.PublicId, Mount = mount.PublicId,
                Requester = requester == null ? (Guid?)null : requester.PublicId,
            }).ToListAsync(ct);
        return rows.Select(row => TrashOperationSnapshot.FromDomain(row.Operation.ToDomain(
            row.Target, new ContentLocation(row.Space, row.Mount), row.Requester))).ToArray();
    }
}
