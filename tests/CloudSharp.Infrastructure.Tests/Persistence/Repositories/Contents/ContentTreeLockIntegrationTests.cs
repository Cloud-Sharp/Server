using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Memberships;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Infrastructure.Persistence.Entities;
using Dapper;
using FluentResults;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Contents;

/// <summary>RP-29 IContentTreeLock.AcquireAsync의 PostgreSQL 계약이다.</summary>
[TestFixture]
[Category("Integration")]
[Category("FolderRepositoryContract")]
[NonParallelizable]
[Explicit]
public sealed class ContentTreeLockIntegrationTests
{
    private const string UnknownEnumDatabase = "cloudsharp_folder_lock_unknown_enum";

    private FolderRepositoryTestDatabase? database;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        database = new FolderRepositoryTestDatabase("cloudsharp_folder_lock_tests");
        await database.StartAsync();
    }

    [SetUp]
    public async Task SetUp()
    {
        await database!.ResetAsync();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        if (database is not null)
        {
            await database.DisposeAsync();
        }
    }

    [Test]
    public async Task AcquireAsync_RP_29_DB_01_WithoutActiveTransaction_ShouldPropagateInvalidOperationException()
    {
        await using var scope = database!.CreateScope();
        Assert.That(scope.Context.Database.CurrentTransaction, Is.Null);

        Assert.ThrowsAsync<InvalidOperationException>(
            () => scope.TreeLock.AcquireAsync(database.MountId, ContentTreeLockMode.Shared));
    }

    [TestCase(ContentTreeLockMode.Shared)]
    [TestCase(ContentTreeLockMode.Exclusive)]
    public async Task AcquireAsync_RP_29_DB_02_WithMissingMount_ShouldReturnSuccessNull(ContentTreeLockMode mode)
    {
        await using var scope = database!.CreateScope();

        var acquired = await scope.ExecutePortAsync(
            ct => scope.TreeLock.AcquireAsync(database.MountId + 1000, mode, ct));

        Assert.Multiple(() =>
        {
            FolderRepositoryAssertions.AssertSuccess(acquired);
            Assert.That(acquired.Value, Is.Null);
        });
    }

    [Test]
    public async Task AcquireAsync_RP_29_DB_03_WhileSharedLockHeld_ShouldGrantSecondSharedLock()
    {
        var mountId = database!.MountId;
        await using var holderScope = database.CreateScope();
        await using var holder = await FolderRepositoryLocking.HoldAsync(holderScope, mountId, ContentTreeLockMode.Shared);
        await using var waiterScope = database.CreateScope();
        await using var waiter = await FolderRepositoryLocking.StartWaiterAsync(
            waiterScope, mountId, ContentTreeLockMode.Shared);

        var acquired = await waiter.Call.WaitAsync(FolderRepositoryTestDatabase.Timeout);

        Assert.Multiple(() =>
        {
            FolderRepositoryAssertions.AssertSuccess(acquired);
            Assert.That(acquired.Value, Is.EqualTo(new ContentTreeMountSnapshot(FolderRepositoryTestDatabase.SpaceId, MountStatus.Active)));
        });
        await waiter.CommitAsync();
        await holder.RollbackAsync();
    }

    [TestCase(ContentTreeLockMode.Shared, ContentTreeLockMode.Exclusive)]
    [TestCase(ContentTreeLockMode.Exclusive, ContentTreeLockMode.Shared)]
    [TestCase(ContentTreeLockMode.Exclusive, ContentTreeLockMode.Exclusive)]
    public async Task AcquireAsync_RP_29_DB_04_WhileHolderRollsBack_ShouldWaitThenReturnMountSnapshot(
        ContentTreeLockMode holderMode,
        ContentTreeLockMode waiterMode)
    {
        var mountId = database!.MountId;
        await using var holderScope = database.CreateScope();
        await using var holder = await FolderRepositoryLocking.HoldAsync(holderScope, mountId, holderMode);
        await using var waiterScope = database.CreateScope();
        await using var waiter = await FolderRepositoryLocking.StartWaiterAsync(waiterScope, mountId, waiterMode);
        await using var observer = await database.OpenConnectionAsync();

        await FolderRepositoryLocking.WaitUntilBlockedByAsync(observer, waiter, holder.BackendPid);
        Assert.That(waiter.Call.IsCompleted, Is.False, "The waiter finished while the holder still owned the lock.");

        await holder.RollbackAsync();

        var acquired = await waiter.Call.WaitAsync(FolderRepositoryTestDatabase.Timeout);
        Assert.Multiple(() =>
        {
            FolderRepositoryAssertions.AssertSuccess(acquired);
            Assert.That(acquired.Value, Is.EqualTo(new ContentTreeMountSnapshot(FolderRepositoryTestDatabase.SpaceId, MountStatus.Active)));
        });
        await waiter.CommitAsync();
    }

    [Test]
    public async Task AcquireAsync_RP_29_DB_05_WhileExclusiveLockHeld_ShouldNotBlockForeignKeyCheck()
    {
        var mountId = database!.MountId;
        await using var holderScope = database.CreateScope();
        await using var holder = await FolderRepositoryLocking.HoldAsync(holderScope, mountId, ContentTreeLockMode.Exclusive);
        await using var writerScope = database.CreateScope();
        var grant = new MountUserGrantEntity
        {
            MountId = mountId,
            UserId = FolderRepositoryTestDatabase.OtherUserId,
            AllowMask = MountOverwriteMask.Encode(new HashSet<SpacePermission> { SpacePermission.MountView }),
            DenyMask = 0,
        };
        using var timeLimit = new CancellationTokenSource(FolderRepositoryTestDatabase.Timeout);

        // 배타 모드는 FOR NO KEY UPDATE여야 하므로 FK 검사의 FOR KEY SHARE와 충돌하지 않는다.
        // 시간 상한 안에 끝나지 않으면 잠금을 기다린 것이다.
        Result inserted;
        try
        {
            inserted = await writerScope.Executor.ExecuteAsync(async ct =>
            {
                writerScope.Context.MountUserGrants.Add(grant);
                var saved = await writerScope.UnitOfWork.SaveChangesAsync(ct);
                return saved.ToResult();
            }, cancellationToken: timeLimit.Token);
        }
        catch (Exception exception)
        {
            Assert.Fail($"The grant insert did not finish within the time limit: {exception}");
            return;
        }

        FolderRepositoryAssertions.AssertSuccess(inserted);
        await holder.RollbackAsync();

        await using var independent = await database.OpenConnectionAsync();
        var stored = await independent.QuerySingleAsync<(long MountId, long UserId)>(
            "SELECT mount_id, user_id FROM mount_user_grants WHERE mount_id = @MountId AND user_id = @UserId",
            new { MountId = mountId, UserId = FolderRepositoryTestDatabase.OtherUserId });
        Assert.That(stored, Is.EqualTo((mountId, FolderRepositoryTestDatabase.OtherUserId)));
    }

    [TestCase(ContentTreeLockMode.Shared)]
    [TestCase(ContentTreeLockMode.Exclusive)]
    public async Task AcquireAsync_RP_29_DB_06_WhileArchiveCommitIsPending_ShouldWaitAndReturnArchivedMount(
        ContentTreeLockMode mode)
    {
        var mountId = database!.MountId;
        var archivedAt = FolderRepositoryTestDatabase.UpdatedAt.AddMinutes(1);
        await using var archiver = await database.OpenConnectionAsync();
        await using var archiveTransaction = await archiver.BeginTransactionAsync();
        await archiver.ExecuteAsync("""
            UPDATE mounts
            SET status = 'ARCHIVED', archived_at = @ArchivedAt, updated_at = @ArchivedAt, version = version + 1
            WHERE id = @MountId
            """, new { MountId = mountId, ArchivedAt = archivedAt }, archiveTransaction);
        var archiverPid = await archiver.QuerySingleAsync<int>("SELECT pg_backend_pid()");

        await using var waiterScope = database.CreateScope();
        await using var waiter = await FolderRepositoryLocking.StartWaiterAsync(waiterScope, mountId, mode);
        await using var observer = await database.OpenConnectionAsync();

        await FolderRepositoryLocking.WaitUntilBlockedByAsync(observer, waiter, archiverPid);
        Assert.That(waiter.Call.IsCompleted, Is.False, "The waiter finished before the archive commit.");

        await archiveTransaction.CommitAsync();

        var acquired = await waiter.Call.WaitAsync(FolderRepositoryTestDatabase.Timeout);
        Assert.Multiple(() =>
        {
            FolderRepositoryAssertions.AssertSuccess(acquired);
            Assert.That(acquired.Value, Is.EqualTo(new ContentTreeMountSnapshot(FolderRepositoryTestDatabase.SpaceId, MountStatus.Archived)));
        });
        await waiter.CommitAsync();
    }

    [Test]
    public async Task AcquireAsync_RP_29_DB_07_WithUnknownStatusLabel_ShouldPropagateInvalidOperationException()
    {
        // ADD VALUE로 추가한 enum 라벨은 되돌릴 수 없어 이 케이스만 쓰는 데이터베이스에 만든다.
        await using var admin = await database!.OpenConnectionAsync();
        await admin.ExecuteAsync($"CREATE DATABASE {UnknownEnumDatabase}");
        var unknownConnectionString = new NpgsqlConnectionStringBuilder(database.ConnectionString)
        {
            Database = UnknownEnumDatabase,
        }.ConnectionString;
        var unknownServices = FolderRepositoryTestDatabase.CreateServices(unknownConnectionString);
        try
        {
            await using (var schemaScope = new FolderRepositoryScope(unknownServices.CreateAsyncScope()))
            {
                await schemaScope.Context.Database.EnsureCreatedAsync();
            }

            await using var unknown = new NpgsqlConnection(unknownConnectionString);
            await unknown.OpenAsync();
            await unknown.ExecuteAsync("ALTER TYPE mount_status_t ADD VALUE 'UNMAPPED_STATUS'");
            var mountId = await unknown.QuerySingleAsync<long>("""
                WITH new_user AS (
                    INSERT INTO users (id, public_id, email, normalized_email, password_hash, created_at, updated_at)
                    VALUES (1, gen_random_uuid(), 'unknown-label@example.com', 'UNKNOWN-LABEL@EXAMPLE.COM', 'test-hash', @Now, @Now)
                    RETURNING id
                ), new_space AS (
                    INSERT INTO spaces (id, public_id, owner_user_id, name, created_at, updated_at)
                    SELECT 1, gen_random_uuid(), id, 'Unknown label space', @Now, @Now FROM new_user
                    RETURNING id
                )
                INSERT INTO mounts (id, public_id, space_id, name, visibility, status, created_at, updated_at)
                SELECT 1, gen_random_uuid(), id, 'Unknown label mount', 'PRIVATE', 'UNMAPPED_STATUS', @Now, @Now FROM new_space
                RETURNING id;
                """, new { Now = FolderRepositoryTestDatabase.CreatedAt });

            await using var scope = new FolderRepositoryScope(unknownServices.CreateAsyncScope());

            Assert.ThrowsAsync<InvalidOperationException>(
                () => scope.ExecutePortAsync(ct => scope.TreeLock.AcquireAsync(mountId, ContentTreeLockMode.Shared, ct)));
        }
        finally
        {
            await unknownServices.DisposeAsync();
            await admin.ExecuteAsync($"DROP DATABASE {UnknownEnumDatabase} WITH (FORCE)");
        }
    }

    [Test]
    public async Task AcquireAsync_RP_29_DB_08_WhenWaitingSessionIsTerminated_ShouldReturnDependencyUnavailable()
    {
        var mountId = database!.MountId;
        await using var holderScope = database.CreateScope();
        await using var holder = await FolderRepositoryLocking.HoldAsync(holderScope, mountId, ContentTreeLockMode.Exclusive);
        await using var waiterScope = database.CreateScope();
        await using var waiter = await FolderRepositoryLocking.StartWaiterAsync(waiterScope, mountId, ContentTreeLockMode.Shared);
        await using var observer = await database.OpenConnectionAsync();

        var waiterPid = await FolderRepositoryLocking.WaitUntilBlockedByAsync(observer, waiter, holder.BackendPid);
        Assert.That(await observer.QuerySingleAsync<bool>(
            "SELECT pg_terminate_backend(@Pid)", new { Pid = waiterPid }), Is.True);

        // 트랜잭션 정리 전에 관찰한 포트 결과다. 정리는 waiter의 DisposeAsync에서 한다.
        var acquired = await waiter.Call.WaitAsync(FolderRepositoryTestDatabase.Timeout);

        FolderRepositoryAssertions.AssertErrorCode(acquired, ErrorCodes.Common.DependencyUnavailable);
        await holder.RollbackAsync();
    }
}
