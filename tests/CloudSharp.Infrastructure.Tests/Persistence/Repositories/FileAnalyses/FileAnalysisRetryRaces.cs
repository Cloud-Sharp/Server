using System.Diagnostics;
using CloudSharp.Core.Abstractions.Persistence.FileAnalyses;
using CloudSharp.Core.Abstractions.Persistence.Files;
using Dapper;
using FluentResults;
using Npgsql;
using NUnit.Framework;
using ContentFile = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.FileAnalyses;

/// <summary>수동 재시도와 보관·삭제의 선후를 정하는 SQL, 잠금 관찰과 포트 대역이다.</summary>
internal static class FileAnalysisRetryRaces
{
    public const string SetSpaceStatusSql = """
        UPDATE spaces
        SET status = @Status::space_status_t, version = version + 1,
            archived_at = CASE WHEN @Status = 'ARCHIVED' THEN @At::timestamptz END,
            deleting_at = CASE WHEN @Status IN ('DELETING', 'DELETED') THEN @At::timestamptz END,
            deleted_at = CASE WHEN @Status = 'DELETED' THEN @At::timestamptz END
        WHERE id = @SpaceId
        """;

    public const string ArchiveMountSql =
        "UPDATE mounts SET status = 'ARCHIVED', archived_at = @At, version = version + 1 WHERE id = @MountId";

    public const string SetFileStatusSql = """
        UPDATE directory_entries
        SET lifecycle_status = @Status::content_lifecycle_status_t, version = version + 1, trashed_at = @At,
            purged_at = CASE WHEN @Status = 'PURGED' THEN @At::timestamptz END, updated_at = @At
        WHERE id = @FileId
        """;

    /// <summary>지정한 세션을 기다리는 세션이 생길 때까지 관찰한다.</summary>
    public static Task WaitUntilBlockingAsync(NpgsqlConnection observer, int blockerPid, Task waiter) =>
        WaitAsync(observer, "SELECT EXISTS (SELECT 1 FROM pg_stat_activity WHERE @Pid = ANY(pg_blocking_pids(pid)))",
            blockerPid, waiter);

    /// <summary>지정한 세션이 다른 세션을 기다릴 때까지 관찰한다.</summary>
    public static Task WaitUntilBlockedAsync(NpgsqlConnection observer, int waiterPid, Task waiter) =>
        WaitAsync(observer, "SELECT cardinality(pg_blocking_pids(@Pid)) > 0", waiterPid, waiter);

    private static async Task WaitAsync(NpgsqlConnection observer, string sql, int pid, Task waiter)
    {
        var elapsed = Stopwatch.StartNew();
        while (!await observer.ExecuteScalarAsync<bool>(sql, new { Pid = pid }))
        {
            if (waiter.IsCompleted) throw new AssertionException("The waiter finished without waiting for the lock.");
            if (elapsed.Elapsed > FolderRepositoryTestDatabase.Timeout) Assert.Fail("The waiter never waited for the lock.");
            await Task.Delay(20);
        }
    }
}

/// <summary>감사를 등록한 재시도 트랜잭션을 저장하기 직전에 붙잡는다. 잠금은 모두 얻은 상태다.</summary>
internal sealed class HeldAuditWriter(IFileAnalysisAuditWriter inner, bool rollBack = false) : IFileAnalysisAuditWriter
{
    private readonly TaskCompletionSource reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource released = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task Reached => reached.Task;

    public void Release() => released.TrySetResult();

    public async Task<Result> RecordRetryAsync(FileAnalysisRetryAudit audit, CancellationToken cancellationToken = default)
    {
        var recorded = await inner.RecordRetryAsync(audit, cancellationToken);
        reached.TrySetResult();
        await released.Task.WaitAsync(FolderRepositoryTestDatabase.Timeout, cancellationToken);
        return rollBack ? Result.Fail("roll back the held retry") : recorded;
    }

    public Task<Result> RecordMalwareDetectionAsync(
        FileMalwareDetectionAudit audit, CancellationToken cancellationToken = default) =>
        inner.RecordMalwareDetectionAsync(audit, cancellationToken);
}

/// <summary>처음 <paramref name="conflicts"/>번의 파일 변경을 틀린 버전으로 등록해 저장할 때 실제 버전 충돌을 낸다.</summary>
internal sealed class ConflictingFileWriter(IFileWriter inner, int conflicts) : IFileWriter
{
    private int remaining = conflicts;

    public List<long> ExpectedVersions { get; } = [];

    public Task<Result> UpdateAsync(ContentFile file, long expectedVersion, CancellationToken cancellationToken = default)
    {
        ExpectedVersions.Add(expectedVersion);
        return inner.UpdateAsync(file, remaining-- > 0 ? expectedVersion + 100 : expectedVersion, cancellationToken);
    }
}
