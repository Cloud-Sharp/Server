using CloudSharp.Core.Abstractions.Persistence.Trash;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.TrashOperations;
using CloudSharp.Core.UseCases.Trash.Recoveries;
using CloudSharp.Infrastructure.Persistence.DbContext;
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
            return (await context.ReadSnapshotsAsync(locked, ct)).SingleOrDefault();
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
            var rows = await context.ReadSnapshotsAsync(candidates, ct);
            return rows.Where(x => settings.IsDue(x, now)).ToArray();
        }, cancellationToken);
}
