using System.Diagnostics;
using CloudSharp.Core.Abstractions.Persistence.Contents;
using Dapper;
using FluentResults;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories;

/// <summary>
/// 잠금 보유자와 대기자를 pg_blocking_pids로 맞춘다. 보유자는 트랜잭션을 열어 둔 채 포트로 Mount를 잠그고,
/// 대기자는 별도 scope의 트랜잭션에서 포트를 호출한다. 모든 대기는 시간 상한 안에서 끝낸다.
/// </summary>
internal static class FolderRepositoryLocking
{
    /// <summary>scope의 트랜잭션에서 포트로 Mount를 잠근 보유자를 만든다. 해제는 호출자가 commit하거나 rollback한다.</summary>
    public static async Task<HeldTreeLock> HoldAsync(
        FolderRepositoryScope scope,
        long mountId,
        ContentTreeLockMode mode,
        CancellationToken cancellationToken = default)
    {
        var transaction = await scope.Context.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var acquired = await scope.TreeLock.AcquireAsync(mountId, mode, cancellationToken);
            Assert.That(acquired.IsSuccess, Is.True, acquired.ToString());
            return new HeldTreeLock(transaction, acquired.Value!, await scope.GetBackendPidAsync(cancellationToken));
        }
        catch
        {
            await DisposeQuietlyAsync(transaction);
            throw;
        }
    }

    /// <summary>scope의 새 트랜잭션에서 포트 호출을 시작하는 대기자를 만든다. 결과는 commit 전의 포트 결과다.</summary>
    public static async Task<TreeLockWaiter> StartWaiterAsync(
        FolderRepositoryScope scope,
        long mountId,
        ContentTreeLockMode mode,
        CancellationToken cancellationToken = default)
    {
        // 실행기의 기본 격리 수준과 같은 PostgreSQL 기본 READ COMMITTED로 둔다. 잠금을 얻은 뒤에는 최신 커밋 행을 읽는다.
        var transaction = await scope.Context.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var started = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var call = AcquireAsync(scope, mountId, mode, started, cancellationToken);
            return new TreeLockWaiter(transaction, call, started.Task);
        }
        catch
        {
            await DisposeQuietlyAsync(transaction);
            throw;
        }
    }

    /// <summary>대기자가 보유자를 기다리는 것을 확인한다. 대기자가 먼저 끝나거나 상한을 넘으면 실패다.</summary>
    public static async Task<int> WaitUntilBlockedByAsync(
        NpgsqlConnection observer,
        TreeLockWaiter waiter,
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

    private static async Task<Result<ContentTreeMountSnapshot?>> AcquireAsync(
        FolderRepositoryScope scope,
        long mountId,
        ContentTreeLockMode mode,
        TaskCompletionSource<int> started,
        CancellationToken cancellationToken)
    {
        started.TrySetResult(await scope.GetBackendPidAsync(cancellationToken));
        return await scope.TreeLock.AcquireAsync(mountId, mode, cancellationToken);
    }

    private static string Describe(Task<Result<ContentTreeMountSnapshot?>> task) =>
        task.IsCompletedSuccessfully ? task.Result.ToString() : task.Exception!.GetBaseException().ToString();
}

/// <summary>포트로 잠근 Mount의 트랜잭션을 열어 둔 보유자다.</summary>
internal sealed class HeldTreeLock(
    IDbContextTransaction transaction,
    ContentTreeMountSnapshot snapshot,
    int backendPid) : IAsyncDisposable
{
    public ContentTreeMountSnapshot Snapshot { get; } = snapshot;

    public int BackendPid { get; } = backendPid;

    public Task RollbackAsync() => transaction.RollbackAsync();

    public Task CommitAsync() => transaction.CommitAsync();

    public ValueTask DisposeAsync() => transaction.DisposeAsync();
}

/// <summary>다른 세션의 잠금을 기다리는 포트 호출이다. <see cref="Call"/>은 commit 전의 포트 결과를 담는다.</summary>
internal sealed class TreeLockWaiter(IDbContextTransaction transaction, Task<Result<ContentTreeMountSnapshot?>> call, Task<int> startedPid)
    : IAsyncDisposable
{
    public Task<Result<ContentTreeMountSnapshot?>> Call { get; } = call;

    public Task<int> StartedPid { get; } = startedPid;

    public Task CommitAsync() => transaction.CommitAsync();

    public ValueTask DisposeAsync() => new(FolderRepositoryLocking.DisposeQuietlyAsync(transaction));
}
