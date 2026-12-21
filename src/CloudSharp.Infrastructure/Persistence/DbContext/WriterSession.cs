using FluentResults;
using Microsoft.EntityFrameworkCore;

namespace CloudSharp.Infrastructure.Persistence.DbContext;

internal static class WriterSession
{
    public static void RequireTransaction(this AppDbContext db, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("An active transaction is required for this write.");
    }

    // 관련 변경에 PK가 먼저 필요하다. INSERT와 Outbox는 UnitOfWork가 한 번에 저장한다.
    public static Task<Result<long>> ReserveIdentityAsync(
        this AppDbContext db, string table, CancellationToken cancellationToken) =>
        db.ExecuteReadAsync((context, ct) => context.Database
            .SqlQuery<long>($"SELECT nextval(pg_get_serial_sequence({table}, 'id')) AS \"Value\"")
            .SingleAsync(ct), cancellationToken);
}
