using System.Data;
using System.Data.Common;
using System.Diagnostics;
using CloudSharp.Core.Abstractions.Persistence.Workers;
using CloudSharp.Core.Domain.Workers;
using Dapper;
using FluentResults;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Workers;

/// <summary>
/// 실행 이력 저장소 경합의 보유자·대기자·관찰 연결을 맞춘다. 대기는 pg_blocking_pids로 확인하고
/// 모든 경합은 <see cref="JobExecutionTestDatabase.Timeout"/> 안에서 끝낸다.
/// </summary>
internal static class JobExecutionTestLocking
{
    /// <summary>scope의 READ COMMITTED 트랜잭션을 열어 둔다. 해제는 호출자가 commit하거나 rollback한다.</summary>
    public static async Task<HeldJobTransaction> BeginTransactionAsync(
        JobExecutionScope scope, CancellationToken cancellationToken = default)
    {
        // 실행기의 기본 격리 수준과 같은 PostgreSQL 기본 READ COMMITTED로 둔다.
        var transaction = await scope.Context.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var backendPid = await scope.GetBackendPidAsync(cancellationToken);
            return new HeldJobTransaction(transaction, backendPid);
        }
        catch
        {
            await DisposeQuietlyAsync(transaction);
            throw;
        }
    }

    /// <summary>관찰 연결이 worker_job_executions에 ACCESS EXCLUSIVE 잠금을 잡고 트랜잭션을 유지한다.</summary>
    public static async Task<JobExecutionTableLock> HoldTableLockAsync(JobExecutionTestDatabase database)
    {
        var connection = await database.OpenConnectionAsync();
        var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        try
        {
            await connection.ExecuteAsync(new CommandDefinition(
                "LOCK TABLE worker_job_executions IN ACCESS EXCLUSIVE MODE", transaction: transaction));
            var backendPid = await connection.QuerySingleAsync<int>(new CommandDefinition(
                "SELECT pg_backend_pid()", transaction: transaction));
            return new JobExecutionTableLock(connection, transaction, backendPid);
        }
        catch
        {
            await DisposeQuietlyAsync(transaction);
            await connection.DisposeAsync();
            throw;
        }
    }

    /// <summary>관찰 연결이 지정 JobId의 행을 FOR UPDATE로 잠그고 트랜잭션을 유지한다.</summary>
    public static async Task<JobExecutionRowLock> HoldRowLockAsync(
        JobExecutionTestDatabase database, Guid jobId)
    {
        var connection = await database.OpenConnectionAsync();
        var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        try
        {
            await connection.QuerySingleAsync<long>(new CommandDefinition(
                "SELECT id FROM worker_job_executions WHERE job_id = @JobId FOR UPDATE",
                new { JobId = jobId },
                transaction));
            var backendPid = await connection.QuerySingleAsync<int>(new CommandDefinition(
                "SELECT pg_backend_pid()", transaction: transaction));
            return new JobExecutionRowLock(connection, transaction, backendPid);
        }
        catch
        {
            await DisposeQuietlyAsync(transaction);
            await connection.DisposeAsync();
            throw;
        }
    }

    /// <summary>지정 세션에서 포트 호출을 시작한다. 결과와 예외는 <see cref="PortCall"/>이 그대로 담는다.</summary>
    public static PendingCall<T> StartCall<T>(
        int backendPid,
        Func<CancellationToken, Task<Result<T>>> call,
        CancellationToken cancellationToken = default) =>
        new(backendPid, PortCall.CaptureAsync(call, cancellationToken));

    public static async Task<int> WaitUntilBlockedByAsync<T>(
        NpgsqlConnection observer,
        PendingCall<T> waiter,
        int blockerPid)
    {
        var stopwatch = Stopwatch.StartNew();
        while (true)
        {
            if (waiter.Task.IsCompleted)
            {
                var completed = await waiter.Task;
                throw new AssertionException(
                    $"Waiter session {waiter.BackendPid} finished before it waited for session {blockerPid}: {completed.Describe()}");
            }

            var blockingPids = await observer.QuerySingleAsync<int[]>(
                "SELECT pg_blocking_pids(@Pid)", new { Pid = waiter.BackendPid });
            if (blockingPids.Contains(blockerPid))
            {
                return waiter.BackendPid;
            }

            if (stopwatch.Elapsed >= JobExecutionTestDatabase.Timeout)
            {
                Assert.Fail($"Waiter session {waiter.BackendPid} was not blocked by session {blockerPid}.");
            }

            await Task.Delay(25);
        }
    }

    public static Task<bool> TerminateSessionAsync(NpgsqlConnection observer, int backendPid) =>
        observer.QuerySingleAsync<bool>("SELECT pg_terminate_backend(@Pid)", new { Pid = backendPid });

    public static async Task WaitUntilDatabaseTimeAfterAsync(
        NpgsqlConnection observer, DateTimeOffset boundary, CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();
        while (true)
        {
            var now = await JobExecutionTestDatabase.GetDatabaseTimeAsync(observer, cancellationToken);
            if (now > boundary)
            {
                return;
            }

            if (stopwatch.Elapsed >= JobExecutionTestDatabase.Timeout)
            {
                Assert.Fail($"Database time did not pass {boundary:O} within the test timeout.");
            }

            await Task.Delay(25, cancellationToken);
        }
    }

    /// <summary>NotificationJob과 새 실행 이력 경로가 공유하는 advisory lock 키 문자열이다.</summary>
    public static string NotificationJobLockKey(JobExecutionKey key) =>
        $"{key.ConsumerGroup}/{key.SourceEventId:N}";

    public static Task<bool> TryAdvisoryXactLockAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string key) =>
        connection.QuerySingleAsync<bool>(new CommandDefinition(
            "SELECT pg_try_advisory_xact_lock(hashtextextended(@Key, 0))",
            new { Key = key },
            transaction));

    public static Task AcquireAdvisoryXactLockAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string key) =>
        connection.ExecuteAsync(new CommandDefinition(
            "SELECT pg_advisory_xact_lock(hashtextextended(@Key, 0))",
            new { Key = key },
            transaction));

    public static async Task<int> CountAdvisoryLocksAsync(NpgsqlConnection observer, int backendPid) =>
        await observer.QuerySingleAsync<int>("""
            SELECT COUNT(*) FROM pg_locks WHERE pid = @Pid AND locktype = 'advisory'
            """, new { Pid = backendPid });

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

    public static async Task DisposeQuietlyAsync(DbTransaction transaction)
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
}

/// <summary>scope의 트랜잭션을 열어 둔 보유자다. commit하거나 rollback하면 해제된다.</summary>
internal sealed class HeldJobTransaction(IDbContextTransaction transaction, int backendPid) : IAsyncDisposable
{
    private bool ended;

    public int BackendPid { get; } = backendPid;

    public async Task CommitAsync()
    {
        await transaction.CommitAsync();
        ended = true;
    }

    public async Task RollbackAsync()
    {
        try
        {
            await transaction.RollbackAsync();
        }
        catch (Exception)
        {
            // 세션이 종료됐으면 트랜잭션은 이미 서버에서 끝났다.
        }

        ended = true;
    }

    public Task EndAsync(JobExecutionRepositoryIntegrationTests.TransactionEnding ending) =>
        ending == JobExecutionRepositoryIntegrationTests.TransactionEnding.Commit ? CommitAsync() : RollbackAsync();

    public async ValueTask DisposeAsync()
    {
        if (!ended)
        {
            await RollbackAsync();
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
}

/// <summary>다른 세션의 잠금을 기다리는 포트 호출이다. 결과는 트랜잭션 커밋 전의 포트 반환값이다.</summary>
internal sealed class PendingCall<T>(int backendPid, Task<Captured<T>> task)
{
    public int BackendPid { get; } = backendPid;

    public Task<Captured<T>> Task { get; } = task;

    public async Task<Captured<T>> WaitAsync() =>
        await Task.WaitAsync(JobExecutionTestDatabase.Timeout);

    /// <summary>정리 중 대기 중인 호출이 끝나기를 기다린다. 실패한 결과도 테스트 본문의 결과를 가리지 않는다.</summary>
    public async Task AwaitQuietlyAsync()
    {
        try
        {
            await Task.WaitAsync(JobExecutionTestDatabase.Timeout);
        }
        catch (Exception)
        {
            // 테스트가 이미 실패한 뒤의 정리다.
        }
    }
}

internal sealed class JobExecutionTableLock(
    NpgsqlConnection connection,
    NpgsqlTransaction transaction,
    int backendPid) : IAsyncDisposable
{
    public int BackendPid { get; } = backendPid;

    public async ValueTask DisposeAsync()
    {
        await JobExecutionTestLocking.DisposeQuietlyAsync(transaction);
        await connection.DisposeAsync();
    }
}

internal sealed class JobExecutionRowLock(
    NpgsqlConnection connection,
    NpgsqlTransaction transaction,
    int backendPid) : IAsyncDisposable
{
    public int BackendPid { get; } = backendPid;

    public Task RollbackAsync() => transaction.RollbackAsync();

    public async ValueTask DisposeAsync()
    {
        await JobExecutionTestLocking.DisposeQuietlyAsync(transaction);
        await connection.DisposeAsync();
    }
}
