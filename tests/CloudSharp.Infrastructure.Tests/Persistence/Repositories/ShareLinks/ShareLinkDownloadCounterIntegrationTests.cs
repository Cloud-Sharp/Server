using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using CloudSharp.Core.Common.Tokens;
using CloudSharp.Core.Domain.ShareLinks;
using FluentResults;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.ShareLinks;

/// <summary>RP-88~90 IShareLinkDownloadCounter의 PostgreSQL 계약이다.</summary>
[TestFixture]
[Category("Integration")]
[Category("ShareLinkRepositoryContract")]
[NonParallelizable]
public sealed class ShareLinkDownloadCounterIntegrationTests
{
    public enum CounterMethod
    {
        Attempt,
        Completed,
        Touch,
    }

    private readonly FolderRepositoryTestDatabase database = new("cloudsharp_share_link_counter");
    private ShareLinkRepositoryTestData data = null!;

    [OneTimeSetUp]
    public async Task StartAsync()
    {
        await database.StartAsync();
        data = new ShareLinkRepositoryTestData(database);
    }

    [SetUp]
    public Task ResetAsync() => data.ResetAsync();

    [OneTimeTearDown]
    public async Task StopAsync() => await database.DisposeAsync();

    [Test]
    [Property("CaseId", "RP-88-DB-01")]
    public async Task CounterMethods_ShouldUpdateAtomicallyWithoutChangingVersionPolicyOrOutbox()
    {
        var target = await database.InsertFileAsync(database.MountId, null, "counter-target.txt");
        var t = ShareLinkRepositoryTestData.T;
        var active = await data.InsertShareLinkAsync(
            target,
            ShareLinkStatus.Active,
            title: "Counter active",
            passwordHash: "password-hash-rp88-01",
            expiresAt: t.AddDays(1),
            allowPreview: false,
            allowDownload: true,
            maxDownloadCount: 10,
            downloadAttemptCount: 2,
            downloadCompletedCount: 0,
            version: 3,
            createdAt: t.AddHours(-2),
            updatedAt: t.AddHours(-1));
        var revoked = await data.InsertShareLinkAsync(
            target,
            ShareLinkStatus.Revoked,
            title: "Counter revoked",
            allowPreview: true,
            allowDownload: false,
            downloadAttemptCount: 2,
            downloadCompletedCount: 0,
            version: 3,
            createdAt: t.AddHours(-2),
            updatedAt: t.AddHours(-1),
            revokedAt: t.AddHours(-1));

        await using var sql = await database.OpenConnectionAsync();
        var before = new Dictionary<long, ShareLinkRow>
        {
            [active.Id] = await data.ReadShareLinkAsync(sql, active.Id),
            [revoked.Id] = await data.ReadShareLinkAsync(sql, revoked.Id),
        };
        await using var scope = database.CreateScope();
        Assert.That(scope.Context.Database.CurrentTransaction, Is.Null);
        using var recorder = new NpgsqlCommandRecorder();

        foreach (var seeded in new[] { active, revoked })
        {
            recorder.Clear();
            var attempt = await scope.ShareLinkDownloadCounter.IncrementAttemptAsync(seeded.Id);
            ShareLinkRepositoryAssertions.AssertSuccess(attempt);
            AssertSingleUpdate(recorder, "download_attempt_count", "id");

            recorder.Clear();
            var completed = await scope.ShareLinkDownloadCounter.TryIncrementCompletedAsync(seeded.Id);
            ShareLinkRepositoryAssertions.AssertSuccess(completed);
            Assert.That(completed.Value, Is.True);
            AssertSingleUpdate(recorder,
                "download_completed_count", "download_attempt_count", "max_download_count", "id");

            recorder.Clear();
            var touch = await scope.ShareLinkDownloadCounter.TouchAccessAsync(seeded.Id, t);
            ShareLinkRepositoryAssertions.AssertSuccess(touch);
            AssertSingleUpdate(recorder, "last_accessed_at", "created_at", "id");
        }

        Assert.That(scope.Context.Database.CurrentTransaction, Is.Null);
        foreach (var seeded in new[] { active, revoked })
        {
            var after = await data.ReadShareLinkAsync(sql, seeded.Id);
            Assert.That(after, Is.EqualTo(before[seeded.Id] with
            {
                DownloadAttemptCount = 3,
                DownloadCompletedCount = 1,
                LastAccessedAt = t,
            }));
        }
        Assert.That(await data.CountRowsAsync(sql, "outbox_events"), Is.Zero);
    }

    [Test]
    [Property("CaseId", "RP-88-DB-02")]
    public async Task CounterMethods_WithMissingShareLink_ShouldSucceedWithoutCreatingRow()
    {
        const long missingId = 999_999;
        await using var scope = database.CreateScope();

        var attempt = await scope.ShareLinkDownloadCounter.IncrementAttemptAsync(missingId);
        var completed = await scope.ShareLinkDownloadCounter.TryIncrementCompletedAsync(missingId);
        var touch = await scope.ShareLinkDownloadCounter.TouchAccessAsync(missingId, ShareLinkRepositoryTestData.T);

        Assert.Multiple(() =>
        {
            Assert.That(attempt.IsSuccess, Is.True, attempt.ToString());
            Assert.That(completed.IsSuccess, Is.True, completed.ToString());
            Assert.That(completed.Value, Is.False);
            Assert.That(touch.IsSuccess, Is.True, touch.ToString());
        });
        await using var sql = await database.OpenConnectionAsync();
        await Assert.MultipleAsync(async () =>
        {
            Assert.That(await data.CountRowsAsync(sql, "share_links"), Is.Zero);
            Assert.That(await data.CountRowsAsync(sql, "outbox_events"), Is.Zero);
        });
    }

    [TestCase(CounterMethod.Attempt)]
    [TestCase(CounterMethod.Completed)]
    [TestCase(CounterMethod.Touch)]
    [Property("CaseId", "RP-88-DB-03")]
    public async Task CounterMethods_WhenCallerSessionEndsWhileBlocked_ShouldReturnDependencyUnavailable(
        CounterMethod method)
    {
        var target = await database.InsertFileAsync(database.MountId, null, $"blocked-{method}.txt");
        var t = ShareLinkRepositoryTestData.T;
        var seeded = await data.InsertShareLinkAsync(
            target,
            ShareLinkStatus.Active,
            maxDownloadCount: 5,
            downloadAttemptCount: 2,
            downloadCompletedCount: 0,
            createdAt: t.AddHours(-2),
            updatedAt: t.AddHours(-1));
        await using var sql = await database.OpenConnectionAsync();
        var before = await data.ReadShareLinkAsync(sql, seeded.Id);
        await using var held = await ShareLinkRepositoryLocking.HoldShareLinkRowLockAsync(database, seeded.Id);
        await using var observer = await database.OpenConnectionAsync();
        await using var scope = database.CreateScope();

        var result = method switch
        {
            CounterMethod.Attempt => (ResultBase)await RunBlockedAndTerminateAsync(
                observer, scope, held, ct => scope.ShareLinkDownloadCounter.IncrementAttemptAsync(seeded.Id, ct)),
            CounterMethod.Completed => (ResultBase)await RunBlockedAndTerminateAsync(
                observer, scope, held, ct => scope.ShareLinkDownloadCounter.TryIncrementCompletedAsync(seeded.Id, ct)),
            CounterMethod.Touch => (ResultBase)await RunBlockedAndTerminateAsync(
                observer, scope, held, ct => scope.ShareLinkDownloadCounter.TouchAccessAsync(seeded.Id, t, ct)),
            _ => throw new ArgumentOutOfRangeException(nameof(method)),
        };
        ShareLinkRepositoryAssertions.AssertDependencyUnavailable(result);

        await held.RollbackAsync();
        var after = await data.ReadShareLinkAsync(sql, seeded.Id);
        Assert.That(after, Is.EqualTo(before));
    }

    [Test]
    [Property("CaseId", "RP-88-DB-04")]
    public async Task IncrementAttemptAsync_ShouldCountTwentyConcurrentAttempts()
    {
        var target = await database.InsertFileAsync(database.MountId, null, "concurrent-attempt.txt");
        var t = ShareLinkRepositoryTestData.T;
        var seeded = await data.InsertShareLinkAsync(
            target,
            ShareLinkStatus.Active,
            downloadAttemptCount: 0,
            createdAt: t.AddHours(-2),
            updatedAt: t.AddHours(-1));
        var scopes = Enumerable.Range(0, 20).Select(_ => database.CreateScope()).ToArray();
        try
        {
            await Task.WhenAll(scopes.Select(scope => scope.GetBackendPidAsync()));
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var tasks = scopes.Select(async scope =>
            {
                await start.Task.WaitAsync(FolderRepositoryTestDatabase.Timeout);
                return await scope.ShareLinkDownloadCounter.IncrementAttemptAsync(seeded.Id);
            }).ToArray();
            start.SetResult();
            var results = await Task.WhenAll(tasks).WaitAsync(FolderRepositoryTestDatabase.Timeout);
            foreach (var result in results)
            {
                ShareLinkRepositoryAssertions.AssertSuccess(result);
            }
        }
        finally
        {
            foreach (var scope in scopes)
            {
                await scope.DisposeAsync();
            }
        }

        await using var sql = await database.OpenConnectionAsync();
        var after = await data.ReadShareLinkAsync(sql, seeded.Id);
        var outboxCount = await data.CountRowsAsync(sql, "outbox_events");
        Assert.Multiple(() =>
        {
            Assert.That(after.DownloadAttemptCount, Is.EqualTo(20));
            Assert.That(outboxCount, Is.Zero);
        });
    }

    [Test]
    [Property("CaseId", "RP-89-DB-01")]
    public async Task TryIncrementCompletedAsync_ShouldRespectAttemptAndLimitConditions()
    {
        var target = await database.InsertFileAsync(database.MountId, null, "limit-target.txt");
        var t = ShareLinkRepositoryTestData.T;
        var seeds = new (SeededShareLink Link, long Attempts, long Completed, long? Max, bool Expected)[]
        {
            (await data.InsertShareLinkAsync(target, downloadAttemptCount: 2, downloadCompletedCount: 1,
                createdAt: t.AddHours(-2), updatedAt: t.AddHours(-1)), 2, 1, null, true),
            (await data.InsertShareLinkAsync(target, downloadAttemptCount: 3, downloadCompletedCount: 1,
                maxDownloadCount: 2, createdAt: t.AddHours(-2), updatedAt: t.AddHours(-1)), 3, 1, 2, true),
            (await data.InsertShareLinkAsync(target, downloadAttemptCount: 1, downloadCompletedCount: 1,
                createdAt: t.AddHours(-2), updatedAt: t.AddHours(-1)), 1, 1, null, false),
            (await data.InsertShareLinkAsync(target, downloadAttemptCount: 3, downloadCompletedCount: 2,
                maxDownloadCount: 2, createdAt: t.AddHours(-2), updatedAt: t.AddHours(-1)), 3, 2, 2, false),
        };
        await using var scope = database.CreateScope();
        var results = new List<(bool Expected, bool Actual)>();
        foreach (var seed in seeds)
        {
            var result = await scope.ShareLinkDownloadCounter.TryIncrementCompletedAsync(seed.Link.Id);
            ShareLinkRepositoryAssertions.AssertSuccess(result);
            results.Add((seed.Expected, result.Value));
        }

        Assert.That(results.Select(item => item.Actual).ToArray(),
            Is.EqualTo(results.Select(item => item.Expected).ToArray()));
        await using var sql = await database.OpenConnectionAsync();
        foreach (var seed in seeds)
        {
            var row = await data.ReadShareLinkAsync(sql, seed.Link.Id);
            Assert.Multiple(() =>
            {
                Assert.That(row.DownloadAttemptCount, Is.EqualTo(seed.Attempts));
                Assert.That(row.DownloadCompletedCount, Is.EqualTo(seed.Expected ? seed.Completed + 1 : seed.Completed));
                Assert.That(row.MaxDownloadCount, Is.EqualTo(seed.Max));
            });
        }
    }

    [Test]
    [Property("CaseId", "RP-89-DB-02")]
    public async Task TryIncrementCompletedAsync_ShouldAllowOnlyOneWinnerUnderConcurrentCompletion()
    {
        var target = await database.InsertFileAsync(database.MountId, null, "concurrent-complete.txt");
        var t = ShareLinkRepositoryTestData.T;
        var seeded = await data.InsertShareLinkAsync(
            target,
            ShareLinkStatus.Active,
            maxDownloadCount: 1,
            downloadAttemptCount: 2,
            downloadCompletedCount: 0,
            createdAt: t.AddHours(-2),
            updatedAt: t.AddHours(-1));
        await using var held = await ShareLinkRepositoryLocking.HoldShareLinkRowLockAsync(database, seeded.Id);
        await using var observer = await database.OpenConnectionAsync();
        await using var scopeA = database.CreateScope();
        await using var scopeB = database.CreateScope();

        var callA = await ShareLinkRepositoryLocking.StartPortCallAsync(
            scopeA, ct => scopeA.ShareLinkDownloadCounter.TryIncrementCompletedAsync(seeded.Id, ct));
        var callB = await ShareLinkRepositoryLocking.StartPortCallAsync(
            scopeB, ct => scopeB.ShareLinkDownloadCounter.TryIncrementCompletedAsync(seeded.Id, ct));
        await ShareLinkRepositoryLocking.WaitUntilBlockedByAsync(observer, callA, held.BackendPid);
        await ShareLinkRepositoryLocking.WaitUntilBlockedByAsync(observer, callB, callA.BackendPid);

        await held.RollbackAsync();
        var resultA = await callA.Call.WaitAsync(FolderRepositoryTestDatabase.Timeout);
        var resultB = await callB.Call.WaitAsync(FolderRepositoryTestDatabase.Timeout);
        ShareLinkRepositoryAssertions.AssertSuccess(resultA);
        ShareLinkRepositoryAssertions.AssertSuccess(resultB);
        Assert.That(new[] { resultA.Value, resultB.Value }.Count(value => value), Is.EqualTo(1));

        await using var sql = await database.OpenConnectionAsync();
        var after = await data.ReadShareLinkAsync(sql, seeded.Id);
        Assert.Multiple(() =>
        {
            Assert.That(after.DownloadAttemptCount, Is.EqualTo(2));
            Assert.That(after.DownloadCompletedCount, Is.EqualTo(1));
            Assert.That(after.MaxDownloadCount, Is.EqualTo(1));
        });
    }

    [TestCase(true)]
    [TestCase(false)]
    [Property("CaseId", "RP-89-DB-03")]
    public async Task TryIncrementCompletedAsync_ShouldReevaluateLockAfterCompetingLimitCommitOrRollback(
        bool commit)
    {
        var target = await database.InsertFileAsync(database.MountId, null, "limit-race.txt");
        var t = ShareLinkRepositoryTestData.T;
        var seeded = await data.InsertShareLinkAsync(
            target,
            ShareLinkStatus.Active,
            title: "Before limit",
            allowPreview: true,
            allowDownload: true,
            maxDownloadCount: 5,
            downloadAttemptCount: 3,
            downloadCompletedCount: 1,
            version: 3,
            createdAt: t.AddHours(-2),
            updatedAt: t.AddHours(-2));
        await using var scopeA = database.CreateScope();
        await using var scopeB = database.CreateScope();
        await using var observer = await database.OpenConnectionAsync();
        var saved = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var aTask = scopeA.Executor.ExecuteAsync(async ct =>
        {
            var row = await scopeA.Context.ShareLinks.AsNoTracking()
                .SingleAsync(link => link.Id == seeded.Id, ct);
            var link = row.ToDomain(default);
            var changed = link.UpdatePolicy(link.Policy with { MaxDownloadCount = 1 }, t);
            if (changed.IsFailed) return changed;
            var registered = await scopeA.ShareLinks.UpdateAsync(link, 3, ct);
            if (registered.IsFailed) return registered;
            var saveResult = await scopeA.UnitOfWork.SaveChangesAsync(ct);
            if (saveResult.IsFailed) return Result.Fail(saveResult.Errors);
            var aPid = await scopeA.GetBackendPidAsync(ct);
            saved.TrySetResult(aPid);
            await release.Task.WaitAsync(FolderRepositoryTestDatabase.Timeout, ct);
            return commit ? Result.Ok() : Result.Fail("force rollback");
        });

        try
        {
            var aPid = await saved.Task.WaitAsync(FolderRepositoryTestDatabase.Timeout);
            var callB = await ShareLinkRepositoryLocking.StartPortCallAsync(
                scopeB, ct => scopeB.ShareLinkDownloadCounter.TryIncrementCompletedAsync(seeded.Id, ct));
            await ShareLinkRepositoryLocking.WaitUntilBlockedByAsync(observer, callB, aPid);
            release.TrySetResult();
            var aResult = await aTask.WaitAsync(FolderRepositoryTestDatabase.Timeout);
            var bResult = await callB.Call.WaitAsync(FolderRepositoryTestDatabase.Timeout);
            if (commit)
            {
                ShareLinkRepositoryAssertions.AssertSuccess(aResult);
            }
            else
            {
                Assert.That(aResult.IsFailed, Is.True);
            }
            ShareLinkRepositoryAssertions.AssertSuccess(bResult);
            Assert.That(bResult.Value, Is.EqualTo(!commit));
        }
        finally
        {
            release.TrySetResult();
            try
            {
                await aTask.WaitAsync(FolderRepositoryTestDatabase.Timeout);
            }
            catch (Exception)
            {
                // 실패한 테스트 정리 중 원래 실패를 가리지 않는다.
            }
        }

        await using var sql = await database.OpenConnectionAsync();
        var after = await data.ReadShareLinkAsync(sql, seeded.Id);
        if (commit)
        {
            Assert.Multiple(() =>
            {
                Assert.That(after.DownloadCompletedCount, Is.EqualTo(1));
                Assert.That(after.MaxDownloadCount, Is.EqualTo(1));
                Assert.That(after.Version, Is.EqualTo(4));
            });
        }
        else
        {
            Assert.Multiple(() =>
            {
                Assert.That(after.DownloadCompletedCount, Is.EqualTo(2));
                Assert.That(after.MaxDownloadCount, Is.EqualTo(5));
                Assert.That(after.Version, Is.EqualTo(3));
            });
        }
    }

    [Test]
    [Property("CaseId", "RP-90-DB-01")]
    public async Task TouchAccessAsync_ShouldUpdateOnlyFirstAccessAndFiveMinuteStaleEntries()
    {
        var target = await database.InsertFileAsync(database.MountId, null, "access-target.txt");
        var t = ShareLinkRepositoryTestData.T;
        var created = t.AddDays(-1);
        var fiveMinutesBefore = t.AddMinutes(-5);
        var justInside = ShareLinkRepositoryTestData.AddMicroseconds(fiveMinutesBefore, 1);
        var future = t.AddSeconds(1);
        var seeds = new (SeededShareLink Link, DateTimeOffset? Initial, DateTimeOffset? Expected)[]
        {
            (await data.InsertShareLinkAsync(target, createdAt: created, updatedAt: created,
                lastAccessedAt: fiveMinutesBefore), fiveMinutesBefore, t),
            (await data.InsertShareLinkAsync(target, createdAt: created, updatedAt: created,
                lastAccessedAt: justInside), justInside, justInside),
            (await data.InsertShareLinkAsync(target, createdAt: created, updatedAt: created,
                lastAccessedAt: future), future, future),
            (await data.InsertShareLinkAsync(target, createdAt: created, updatedAt: created,
                lastAccessedAt: null), null, t),
        };
        await using var sql = await database.OpenConnectionAsync();
        var before = new Dictionary<long, ShareLinkRow>();
        foreach (var seed in seeds)
        {
            before[seed.Link.Id] = await data.ReadShareLinkAsync(sql, seed.Link.Id);
        }
        await using var scope = database.CreateScope();

        foreach (var seed in seeds)
        {
            ShareLinkRepositoryAssertions.AssertSuccess(
                await scope.ShareLinkDownloadCounter.TouchAccessAsync(seed.Link.Id, t));
        }

        foreach (var seed in seeds)
        {
            var after = await data.ReadShareLinkAsync(sql, seed.Link.Id);
            Assert.That(after.LastAccessedAt, Is.EqualTo(seed.Expected));
            Assert.That(after, Is.EqualTo(before[seed.Link.Id] with { LastAccessedAt = seed.Expected }));
        }
    }

    [Test]
    [Property("CaseId", "RP-90-DB-02")]
    public async Task TouchAccessAsync_ShouldNotStoreTimeBeforeCreationAndKeepReadsValid()
    {
        var target = await database.InsertFileAsync(database.MountId, null, "early-access.txt");
        var t = ShareLinkRepositoryTestData.T;
        var seeded = await data.InsertShareLinkAsync(
            target,
            ShareLinkStatus.Active,
            createdAt: t,
            updatedAt: t);
        await using var scope = database.CreateScope();

        var early = await scope.ShareLinkDownloadCounter.TouchAccessAsync(
            seeded.Id, ShareLinkRepositoryTestData.AddMicroseconds(t, -1));
        ShareLinkRepositoryAssertions.AssertSuccess(early);

        await using (var sql = await database.OpenConnectionAsync())
        {
            Assert.That((await data.ReadShareLinkAsync(sql, seeded.Id)).LastAccessedAt, Is.Null);
        }

        var reader = await scope.ShareLinkReader.ReadAsync(database.MountId, seeded.PublicId);
        var tokenReader = await scope.ShareLinkAccess.FindByTokenHashAsync(
            TokenHash.Reconstitute(seeded.TokenHash));
        var idReader = await scope.ShareLinkAccess.FindByIdAsync(seeded.Id);
        Assert.Multiple(() =>
        {
            Assert.That(reader.IsSuccess, Is.True, reader.ToString());
            Assert.That(reader.Value, Is.Not.Null);
            Assert.That(tokenReader.IsSuccess, Is.True, tokenReader.ToString());
            Assert.That(tokenReader.Value, Is.Not.Null);
            Assert.That(idReader.IsSuccess, Is.True, idReader.ToString());
            Assert.That(idReader.Value, Is.Not.Null);
            Assert.That(tokenReader.Value!.Link.LastAccessedAt, Is.Null);
            Assert.That(idReader.Value!.Link.LastAccessedAt, Is.Null);
        });

        var current = await scope.ShareLinkDownloadCounter.TouchAccessAsync(seeded.Id, t);
        ShareLinkRepositoryAssertions.AssertSuccess(current);
        await using var verify = await database.OpenConnectionAsync();
        Assert.That((await data.ReadShareLinkAsync(verify, seeded.Id)).LastAccessedAt, Is.EqualTo(t));
    }

    [TestCase(true)]
    [TestCase(false)]
    [Property("CaseId", "RP-90-DB-03")]
    public async Task TouchAccessAsync_ShouldRespectCompetingAccessUpdateCommitOrRollback(bool commit)
    {
        var target = await database.InsertFileAsync(database.MountId, null, "access-race.txt");
        var t = ShareLinkRepositoryTestData.T;
        var created = t.AddDays(-1);
        var seeded = await data.InsertShareLinkAsync(
            target,
            ShareLinkStatus.Active,
            createdAt: created,
            updatedAt: created);
        await using var scopeA = database.CreateScope();
        await using var scopeB = database.CreateScope();
        await using var observer = await database.OpenConnectionAsync();
        var saved = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var aTask = scopeA.Executor.ExecuteAsync(async ct =>
        {
            var affected = await scopeA.ExecuteSqlAsync(
                "UPDATE share_links SET last_accessed_at = @At WHERE id = @Id",
                new { At = t, seeded.Id }, ct);
            if (affected != 1) return Result.Fail("The share link was not updated.");
            var aPid = await scopeA.GetBackendPidAsync(ct);
            saved.TrySetResult(aPid);
            await release.Task.WaitAsync(FolderRepositoryTestDatabase.Timeout, ct);
            return commit ? Result.Ok() : Result.Fail("force rollback");
        });

        try
        {
            var aPid = await saved.Task.WaitAsync(FolderRepositoryTestDatabase.Timeout);
            var callB = await ShareLinkRepositoryLocking.StartPortCallAsync(
                scopeB, ct => scopeB.ShareLinkDownloadCounter.TouchAccessAsync(seeded.Id, t.AddSeconds(1), ct));
            await ShareLinkRepositoryLocking.WaitUntilBlockedByAsync(observer, callB, aPid);
            release.TrySetResult();
            var aResult = await aTask.WaitAsync(FolderRepositoryTestDatabase.Timeout);
            var bResult = await callB.Call.WaitAsync(FolderRepositoryTestDatabase.Timeout);
            if (commit)
            {
                ShareLinkRepositoryAssertions.AssertSuccess(aResult);
            }
            else
            {
                Assert.That(aResult.IsFailed, Is.True);
            }
            ShareLinkRepositoryAssertions.AssertSuccess(bResult);
        }
        finally
        {
            release.TrySetResult();
            try
            {
                await aTask.WaitAsync(FolderRepositoryTestDatabase.Timeout);
            }
            catch (Exception)
            {
                // 실패한 테스트 정리 중 원래 실패를 가리지 않는다.
            }
        }

        await using var sql = await database.OpenConnectionAsync();
        var after = await data.ReadShareLinkAsync(sql, seeded.Id);
        Assert.That(after.LastAccessedAt, Is.EqualTo(commit ? t : t.AddSeconds(1)));
    }

    [Test]
    [Property("CaseId", "RP-90-DB-02")]
    [Property("Coverage", "WriteOnly")]
    public async Task TouchAccessAsync_WriteOnly_ShouldRejectEarlyTimestampAndAllowDomainRestore()
    {
        var target = await database.InsertFileAsync(database.MountId, null, "write-only-early-access.txt");
        var t = ShareLinkRepositoryTestData.T;
        var seeded = await data.InsertShareLinkAsync(
            target,
            ShareLinkStatus.Active,
            createdAt: t,
            updatedAt: t);
        await using var scope = database.CreateScope();

        var early = await scope.ShareLinkDownloadCounter.TouchAccessAsync(
            seeded.Id, ShareLinkRepositoryTestData.AddMicroseconds(t, -1));
        ShareLinkRepositoryAssertions.AssertSuccess(early);
        var earlyRow = await scope.Context.ShareLinks.AsNoTracking()
            .SingleAsync(link => link.Id == seeded.Id);
        var restored = earlyRow.ToDomain(default);
        Assert.Multiple(() =>
        {
            Assert.That(earlyRow.LastAccessedAt, Is.Null);
            Assert.That(restored.LastAccessedAt, Is.Null);
            Assert.That(restored.CreatedAt, Is.EqualTo(t));
        });

        var current = await scope.ShareLinkDownloadCounter.TouchAccessAsync(seeded.Id, t);
        ShareLinkRepositoryAssertions.AssertSuccess(current);
        await using var verify = await database.OpenConnectionAsync();
        Assert.That((await data.ReadShareLinkAsync(verify, seeded.Id)).LastAccessedAt, Is.EqualTo(t));
    }

    private static async Task<T> RunBlockedAndTerminateAsync<T>(
        NpgsqlConnection observer,
        FolderRepositoryScope scope,
        HeldShareLinkRowLock held,
        Func<CancellationToken, Task<T>> call)
        where T : ResultBase
    {
        var portCall = await ShareLinkRepositoryLocking.StartPortCallAsync(scope, call);
        var terminated = false;
        try
        {
            await ShareLinkRepositoryLocking.WaitUntilBlockedByAsync(observer, portCall, held.BackendPid);
            terminated = await ShareLinkRepositoryLocking.TerminateSessionAsync(observer, portCall.BackendPid);
            Assert.That(terminated, Is.True);
            return await portCall.Call.WaitAsync(FolderRepositoryTestDatabase.Timeout);
        }
        finally
        {
            if (!terminated && !portCall.Call.IsCompleted)
            {
                await ShareLinkRepositoryLocking.TerminateSessionAsync(observer, portCall.BackendPid);
            }

            try
            {
                await portCall.Call.WaitAsync(TimeSpan.FromSeconds(2));
            }
            catch (Exception)
            {
                // 원래 실패를 가리지 않도록 정리 중 예외는 무시한다.
            }
        }
    }

    private static void AssertSingleUpdate(NpgsqlCommandRecorder recorder, params string[] fragments)
    {
        Assert.That(recorder.CommandCount, Is.EqualTo(1));
        Assert.That(recorder.Statements, Has.Count.EqualTo(1));
        Assert.That(recorder.Queries, Is.Empty);
        var statement = recorder.Statements.Single();
        var lower = statement.ToLowerInvariant();
        Assert.That(statement.TrimStart().StartsWith("UPDATE", StringComparison.OrdinalIgnoreCase), Is.True,
            $"Expected a single UPDATE statement: {statement}");
        Assert.That(lower, Does.Contain("share_links"));
        Assert.That(recorder.UpdateTargets, Has.Member("SHARE_LINKS"));
        foreach (var fragment in fragments)
        {
            Assert.That(lower, Does.Contain(fragment.ToLowerInvariant()),
                $"UPDATE statement must reference {fragment}: {statement}");
        }
    }
}
