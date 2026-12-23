using System.Data;
using System.Diagnostics;
using Dapper;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.ShareLinks;

internal static class ShareLinkRepositoryLocking
{
    public static async Task<HeldShareLinkRowLock> HoldShareLinkRowLockAsync(
        FolderRepositoryTestDatabase database, long shareLinkId)
    {
        var connection = await database.OpenConnectionAsync();
        var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        try
        {
            await connection.QuerySingleAsync<long>(new CommandDefinition(
                "SELECT id FROM share_links WHERE id = @Id FOR UPDATE",
                new { Id = shareLinkId },
                transaction));
            var backendPid = await connection.QuerySingleAsync<int>(new CommandDefinition(
                "SELECT pg_backend_pid()", transaction: transaction));
            return new HeldShareLinkRowLock(connection, transaction, backendPid);
        }
        catch
        {
            await transaction.DisposeAsync();
            await connection.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// 포트 호출을 시작하고 호출한 scope 연결의 PostgreSQL 세션 ID를 함께 돌려준다.
    /// 동기 예외도 완료된 실패 Task로 바꿔 대기 확인과 같은 흐름에서 다룬다.
    /// </summary>
    public static async Task<ShareLinkPortCall<T>> StartPortCallAsync<T>(
        FolderRepositoryScope scope,
        Func<CancellationToken, Task<T>> call,
        CancellationToken cancellationToken = default)
    {
        await scope.Context.Database.OpenConnectionAsync(cancellationToken);
        var backendPid = await scope.GetBackendPidAsync(cancellationToken);
        Task<T> task;
        try
        {
            task = call(cancellationToken);
        }
        catch (Exception exception)
        {
            task = Task.FromException<T>(exception);
        }

        return new ShareLinkPortCall<T>(backendPid, task);
    }

    public static Task<int> WaitUntilBlockedByAsync<T>(
        NpgsqlConnection observer,
        ShareLinkPortCall<T> waiter,
        int blockerPid) =>
        WaitUntilBlockedByAsync(observer, waiter.BackendPid, waiter.Call, blockerPid);

    public static async Task<int> WaitUntilBlockedByAsync(
        NpgsqlConnection observer,
        int waiterPid,
        Task waiterCall,
        int blockerPid)
    {
        var stopwatch = Stopwatch.StartNew();
        while (true)
        {
            if (waiterCall.IsCompleted)
            {
                await waiterCall;
                Assert.Fail(
                    $"Waiter session {waiterPid} finished before waiting for session {blockerPid}.");
            }

            var blockingPids = await observer.QuerySingleAsync<int[]>(
                "SELECT pg_blocking_pids(@Pid)", new { Pid = waiterPid });
            if (blockingPids.Contains(blockerPid))
            {
                return waiterPid;
            }

            if (stopwatch.Elapsed >= FolderRepositoryTestDatabase.Timeout)
            {
                Assert.Fail($"Waiter session {waiterPid} was not blocked by session {blockerPid}.");
            }

            await Task.Delay(25);
        }
    }

    public static Task<bool> TerminateSessionAsync(NpgsqlConnection observer, int backendPid) =>
        RepositoryDatabase.TerminateSessionAsync(observer, backendPid);
}

internal sealed class ShareLinkPortCall<T>(int backendPid, Task<T> call)
{
    public int BackendPid { get; } = backendPid;

    public Task<T> Call { get; } = call;
}

/// <summary>share_links 행 잠금을 잡은 독립 연결·트랜잭션이다. 해제는 호출자가 commit하거나 rollback한다.</summary>
internal sealed class HeldShareLinkRowLock : IAsyncDisposable
{
    public HeldShareLinkRowLock(NpgsqlConnection connection, NpgsqlTransaction transaction, int backendPid)
    {
        Connection = connection;
        Transaction = transaction;
        BackendPid = backendPid;
    }

    public NpgsqlConnection Connection { get; }

    public NpgsqlTransaction Transaction { get; }

    public int BackendPid { get; }

    public Task CommitAsync() => Transaction.CommitAsync();

    public Task RollbackAsync() => Transaction.RollbackAsync();

    public async ValueTask DisposeAsync()
    {
        try
        {
            await Transaction.RollbackAsync();
        }
        catch (Exception)
        {
            // 이미 종료된 연결은 남은 트랜잭션이 없다.
        }

        try
        {
            await Transaction.DisposeAsync();
        }
        catch (Exception)
        {
            // 잠금 해제는 테스트 본문의 결과를 가리지 않는다.
        }

        await Connection.DisposeAsync();
    }
}
