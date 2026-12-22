using System.Data.Common;
using CloudSharp.Infrastructure.Persistence.DbContext;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CloudSharp.Infrastructure.Persistence.Transactions;

/// <summary>직접 연 EF 트랜잭션도 실제 커밋된 뒤에만 Aggregate에서 기록을 지운다.
/// 실행기와 SaveChanges의 암시적 트랜잭션은 각 호출자가 완료를 확인한다.</summary>
internal sealed class OutboxTransactionInterceptor : DbTransactionInterceptor
{
    public static OutboxTransactionInterceptor Instance { get; } = new();

    private static DomainEventCollector? Manual(TransactionEventData data) =>
        data.Context is AppDbContext { Events.InAttempt: false } db
            && db.Events.ManualTransaction == data.TransactionId ? db.Events : null;

    public override void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData) =>
        Manual(eventData)?.Committed();

    public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData,
        CancellationToken cancellationToken = default)
    {
        TransactionCommitted(transaction, eventData);
        return Task.CompletedTask;
    }

    public override void TransactionRolledBack(DbTransaction transaction, TransactionEndEventData eventData) =>
        Manual(eventData)?.Reset();

    public override Task TransactionRolledBackAsync(DbTransaction transaction, TransactionEndEventData eventData,
        CancellationToken cancellationToken = default)
    {
        TransactionRolledBack(transaction, eventData);
        return Task.CompletedTask;
    }
}
