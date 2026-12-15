using System.Diagnostics;
using Dapper;
using Npgsql;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Contents;

/// <summary>
/// directory_entries 테이블 ACCESS EXCLUSIVE 잠금으로 Content reader의 대기를 만든다. reader는 명시적
/// 트랜잭션 없이 호출하고, pg_blocking_pids로 대기를 확인한 뒤에만 취소나 세션 종료를 한다.
/// </summary>
internal static class ContentRepositoryLocking
{
    public static async Task<ContentTableLock> HoldTableLockAsync(FolderRepositoryTestDatabase database)
    {
        var connection = await database.OpenConnectionAsync();
        var transaction = await connection.BeginTransactionAsync();
        try
        {
            await connection.ExecuteAsync(
                "LOCK TABLE directory_entries IN ACCESS EXCLUSIVE MODE", transaction: transaction);
            var backendPid = await connection.QuerySingleAsync<int>(
                "SELECT pg_backend_pid()", transaction: transaction);
            return new ContentTableLock(connection, transaction, backendPid);
        }
        catch
        {
            await transaction.DisposeAsync();
            await connection.DisposeAsync();
            throw;
        }
    }

    /// <summary>reader 호출을 시작한다. 동기 예외도 완료된 실패 Task로 바꿔 대기 확인과 같은 흐름에서 다룬다.</summary>
    public static async Task<ContentReaderCall<T>> StartReaderAsync<T>(
        FolderRepositoryScope scope,
        Func<CancellationToken, Task<T>> call,
        CancellationToken cancellationToken = default)
    {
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

        return new ContentReaderCall<T>(backendPid, task);
    }

    /// <summary>
    /// reader가 보유자의 잠금을 기다리는 것을 확인한다. 이미 끝난 호출(성공·실패)은 대기로 오인하지 않고 즉시 드러낸다.
    /// </summary>
    public static async Task<int> WaitUntilBlockedByAsync<T>(
        NpgsqlConnection observer,
        ContentReaderCall<T> reader,
        int blockerPid)
    {
        var stopwatch = Stopwatch.StartNew();
        while (true)
        {
            if (reader.Call.IsCompleted)
            {
                // 실패한 호출은 원래 예외 그대로 드러내고, 성공한 호출은 대기하지 않은 것이므로 실패로 본다.
                await reader.Call;
                Assert.Fail(
                    $"Reader session {reader.BackendPid} finished before waiting for session {blockerPid}.");
            }

            var blockingPids = await observer.QuerySingleAsync<int[]>(
                "SELECT pg_blocking_pids(@Pid)", new { Pid = reader.BackendPid });
            if (blockingPids.Contains(blockerPid))
            {
                return reader.BackendPid;
            }

            if (stopwatch.Elapsed >= FolderRepositoryTestDatabase.Timeout)
            {
                Assert.Fail(
                    $"Reader session {reader.BackendPid} was not blocked by session {blockerPid}.");
            }

            await Task.Delay(25);
        }
    }

    public static Task<bool> TerminateSessionAsync(NpgsqlConnection observer, int backendPid) =>
        observer.QuerySingleAsync<bool>("SELECT pg_terminate_backend(@Pid)", new { Pid = backendPid });
}

internal sealed class ContentReaderCall<T>(int backendPid, Task<T> call)
{
    public int BackendPid { get; } = backendPid;

    public Task<T> Call { get; } = call;
}

/// <summary>directory_entries ACCESS EXCLUSIVE 잠금을 잡은 독립 연결·트랜잭션이다.</summary>
internal sealed class ContentTableLock(NpgsqlConnection connection, NpgsqlTransaction transaction, int backendPid)
    : IAsyncDisposable
{
    public int BackendPid { get; } = backendPid;

    public async ValueTask DisposeAsync()
    {
        try
        {
            await transaction.RollbackAsync();
        }
        catch (Exception)
        {
            // 이미 종료된 연결은 남은 트랜잭션이 없다.
        }

        try
        {
            await transaction.DisposeAsync();
        }
        catch (Exception)
        {
            // 잠금 해제는 테스트 본문의 결과를 가리지 않는다.
        }

        await connection.DisposeAsync();
    }
}
