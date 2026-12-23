using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace CloudSharp.Infrastructure.Tests.Persistence;

/// <summary>실제 PostgreSQL 커밋 직후 응답을 잃은 상황을 한 번만 재현한다.</summary>
internal sealed class LoseCommitAcknowledgementInterceptor : DbTransactionInterceptor
{
    private bool _armed;

    internal void Arm() => _armed = true;

    public override Task TransactionCommittedAsync(
        DbTransaction transaction,
        TransactionEndEventData eventData,
        CancellationToken cancellationToken = default)
    {
        if (!_armed)
        {
            return Task.CompletedTask;
        }

        _armed = false;
        throw new NpgsqlException("Simulated transport failure after commit.", new IOException());
    }
}
