using System.Diagnostics;
using Dapper;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Tags;

internal enum TagLockProbe
{
    KeyShare,
    Share,
    NoKeyUpdate,
    Update,
}

/// <summary>
/// Tag 포트의 잠금 보유자와 대기자를 pg_blocking_pids로 맞춘다. 대기자는 별도 scope의 READ COMMITTED
/// 트랜잭션에서 포트를 호출하고, 보유자 백엔드 PID는 경합을 시작하기 전에 관찰한다.
/// </summary>
internal static class TagRepositoryLocking
{
    public const string LockNotAvailable = "55P03";

    /// <summary>scope의 새 트랜잭션에서 포트 호출을 시작하는 대기자를 만든다. 호출 전에 백엔드 PID를 기록한다.</summary>
    public static async Task<TagPortWaiter<T>> StartWaiterAsync<T>(
        FolderRepositoryScope scope,
        Func<CancellationToken, Task<T>> call,
        CancellationToken cancellationToken = default)
    {
        // 실행기의 기본 격리 수준과 같은 PostgreSQL 기본 READ COMMITTED로 둔다. 잠금을 얻은 뒤에는 최신 커밋 행을 읽는다.
        var transaction = await scope.Context.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var started = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var callTask = RunAsync(scope, call, started, cancellationToken);
            return new TagPortWaiter<T>(transaction, callTask, started.Task);
        }
        catch
        {
            await DisposeQuietlyAsync(transaction);
            throw;
        }
    }

    /// <summary>대기자가 보유자를 기다리는 것을 확인한다. 대기자가 먼저 끝나거나 상한을 넘으면 실패다.</summary>
    public static async Task<int> WaitUntilBlockedByAsync<T>(
        NpgsqlConnection observer,
        TagPortWaiter<T> waiter,
        int blockerPid)
    {
        var waiterPid = await waiter.StartedPid.WaitAsync(FolderRepositoryTestDatabase.Timeout);
        var stopwatch = Stopwatch.StartNew();
        while (true)
        {
            if (waiter.Call.IsCompleted)
            {
                throw new AssertionException(
                    $"Waiter session {waiterPid} finished before it waited for session {blockerPid}: {Describe(waiter.Call)}");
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

    /// <summary>지정 세션의 백엔드 PID를 읽는다.</summary>
    public static Task<int> GetBackendPidAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction = null) =>
        connection.QuerySingleAsync<int>(
            new CommandDefinition("SELECT pg_backend_pid()", transaction: transaction));

    /// <summary>
    /// 행 잠금을 NOWAIT으로 시도한다. 잠금을 얻으면 null, 호환되지 않아 실패하면 PostgreSQL SQLSTATE를 반환한다.
    /// </summary>
    public static async Task<string?> TryLockAsync(
        NpgsqlConnection connection,
        long tagId,
        TagLockProbe probe,
        NpgsqlTransaction? transaction = null)
    {
        var clause = probe switch
        {
            TagLockProbe.KeyShare => "FOR KEY SHARE NOWAIT",
            TagLockProbe.Share => "FOR SHARE NOWAIT",
            TagLockProbe.NoKeyUpdate => "FOR NO KEY UPDATE NOWAIT",
            TagLockProbe.Update => "FOR UPDATE NOWAIT",
            _ => throw new ArgumentOutOfRangeException(nameof(probe), probe, null),
        };
        try
        {
            await connection.QuerySingleOrDefaultAsync<long?>(
                $"SELECT id FROM tags WHERE id = @TagId {clause}",
                new { TagId = tagId },
                transaction);
            return null;
        }
        catch (PostgresException exception) when (exception.SqlState == LockNotAvailable)
        {
            return exception.SqlState;
        }
    }

    public static Task<bool> TerminateSessionAsync(NpgsqlConnection observer, int backendPid) =>
        observer.QuerySingleAsync<bool>("SELECT pg_terminate_backend(@Pid)", new { Pid = backendPid });

    /// <summary>트랜잭션 정리가 실패해도 테스트 본문의 결과를 가리지 않도록 예외를 무시하고 정리한다.</summary>
    public static async Task DisposeQuietlyAsync(IDbContextTransaction transaction)
    {
        try
        {
            await transaction.RollbackAsync();
        }
        catch (Exception)
        {
            // 종료된 세션처럼 rollback을 보낼 수 없는 연결은 정리할 트랜잭션이 남아 있지 않다.
        }

        try
        {
            await transaction.DisposeAsync();
        }
        catch (Exception)
        {
            // 연결이 끊긴 scope의 정리는 이 테스트의 계약이 아니다.
        }
    }

    private static async Task<T> RunAsync<T>(
        FolderRepositoryScope scope,
        Func<CancellationToken, Task<T>> call,
        TaskCompletionSource<int> started,
        CancellationToken cancellationToken)
    {
        started.TrySetResult(await scope.GetBackendPidAsync(cancellationToken));
        return await call(cancellationToken);
    }

    private static string Describe<T>(Task<T> task)
    {
        if (task.IsCompletedSuccessfully)
        {
            return task.Result is null ? "null" : task.Result.ToString()!;
        }

        return task.Exception?.GetBaseException().ToString() ?? task.Status.ToString();
    }
}

/// <summary>다른 세션의 잠금을 기다리는 포트 호출이다. <see cref="Call"/>은 commit 전의 포트 결과를 담는다.</summary>
internal sealed class TagPortWaiter<T>(IDbContextTransaction transaction, Task<T> call, Task<int> startedPid)
    : IAsyncDisposable
{
    public Task<T> Call { get; } = call;

    public Task<int> StartedPid { get; } = startedPid;

    public Task CommitAsync() => transaction.CommitAsync();

    public Task RollbackAsync() => transaction.RollbackAsync();

    public ValueTask DisposeAsync() => new(TagRepositoryLocking.DisposeQuietlyAsync(transaction));
}
