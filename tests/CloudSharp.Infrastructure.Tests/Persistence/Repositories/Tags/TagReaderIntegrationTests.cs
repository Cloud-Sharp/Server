using CloudSharp.Core.Abstractions.Persistence.Tags;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Tags;
using Dapper;
using FluentResults;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Tags;

/// <summary>RP-49~51 ITagReader의 PostgreSQL 계약이다.</summary>
[TestFixture]
[Explicit]
[Category("Integration")]
[Category("TagRepositoryContract")]
[NonParallelizable]
public sealed class TagReaderIntegrationTests
{
    private FolderRepositoryTestDatabase? database;
    private TagRepositoryTestData? data;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        TagRepositoryContractGate.EnsureEnabled();
        database = new FolderRepositoryTestDatabase("cloudsharp_tag_reader_tests");
        await database.StartAsync();
        data = new TagRepositoryTestData(database);
    }

    [SetUp]
    public async Task SetUp() => await database!.ResetAsync();

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        if (database is not null)
        {
            await database.DisposeAsync();
        }
    }

    [Test]
    public async Task ReadAsync_RP_49_DB_01_WithUserAndDeletedSystemTags_ShouldRestoreEveryStoredField()
    {
        var userTag = await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            "Photos",
            color: "#aB12Cd",
            version: 2,
            createdAt: FolderRepositoryTestDatabase.CreatedAt,
            updatedAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(5));
        var systemCreatedAt = FolderRepositoryTestDatabase.CreatedAt.AddMinutes(10);
        var systemDeletedAt = FolderRepositoryTestDatabase.CreatedAt.AddMinutes(30);
        var systemUpdatedAt = FolderRepositoryTestDatabase.CreatedAt.AddHours(1);
        var systemTag = await data.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            "image",
            status: TagStatus.Deleted,
            createdByUserId: null,
            autoTagKey: TagRepositoryTestData.ImageKey,
            version: 3,
            createdAt: systemCreatedAt,
            updatedAt: systemUpdatedAt,
            deletedAt: systemDeletedAt);
        await using var sql = await database!.OpenConnectionAsync();
        var userRow = await data.ReadTagAsync(sql, userTag.Id);
        var systemRow = await data.ReadTagAsync(sql, systemTag.Id);
        await using var scope = database.CreateScope();
        Assert.That(scope.Context.Database.CurrentTransaction, Is.Null);

        var userResult = await scope.Tags.ReadAsync(FolderRepositoryTestDatabase.SpaceId, userTag.PublicId);
        var systemResult = await scope.Tags.ReadAsync(FolderRepositoryTestDatabase.SpaceId, systemTag.PublicId);

        var restoredUser = FolderRepositoryAssertions.RequireSuccess(userResult);
        var restoredSystem = FolderRepositoryAssertions.RequireSuccess(systemResult);
        Assert.Multiple(() =>
        {
            Assert.That(restoredUser, Is.Not.Null);
            Assert.That(restoredSystem, Is.Not.Null);
            Assert.That(restoredUser!.CreatedByUserId, Is.EqualTo(FolderRepositoryTestDatabase.UserId));
            Assert.That(restoredUser.AutoTagKey, Is.Null);
            Assert.That(restoredUser.DeletedAt, Is.Null);
            Assert.That(restoredSystem!.CreatedByUserId, Is.Null);
            Assert.That(restoredSystem.AutoTagKey, Is.EqualTo(TagRepositoryTestData.ImageKey));
            Assert.That(restoredSystem.DeletedAt, Is.EqualTo(systemDeletedAt));
            Assert.That(scope.Context.ChangeTracker.Entries(), Is.Empty);
        });
        TagRepositoryTestData.AssertTagMatchesRow(restoredUser!, userRow);
        TagRepositoryTestData.AssertTagMatchesRow(restoredSystem!, systemRow);
    }

    [Test]
    public async Task ReadAsync_RP_49_DB_02_WithForeignOrMissingPublicId_ShouldReturnSuccessNull()
    {
        var foreign = await data!.InsertTagAsync(FolderRepositoryTestDatabase.OtherSpaceId, "Foreign");
        await using var scope = database!.CreateScope();

        var foreignResult = await scope.Tags.ReadAsync(FolderRepositoryTestDatabase.SpaceId, foreign.PublicId);
        var missingResult = await scope.Tags.ReadAsync(FolderRepositoryTestDatabase.SpaceId, Guid.CreateVersion7());

        Assert.Multiple(() =>
        {
            FolderRepositoryAssertions.AssertSuccess(foreignResult);
            Assert.That(foreignResult.Value, Is.Null);
            FolderRepositoryAssertions.AssertSuccess(missingResult);
            Assert.That(missingResult.Value, Is.Null);
            Assert.That(scope.Context.ChangeTracker.Entries(), Is.Empty);
        });
    }

    [Test]
    public async Task ReadAsync_RP_49_DB_03_WhileRowIsLockedForUpdate_ShouldReadWithoutWaitingThenRefreshAfterCommit()
    {
        var seeded = await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            "Original",
            version: 5,
            createdAt: FolderRepositoryTestDatabase.CreatedAt,
            updatedAt: FolderRepositoryTestDatabase.CreatedAt);
        var renamedAt = FolderRepositoryTestDatabase.CreatedAt.AddHours(1);
        await using var blocker = await database!.OpenConnectionAsync();
        await using var blockerTransaction = await blocker.BeginTransactionAsync();
        await blocker.ExecuteAsync(
            "SELECT id FROM tags WHERE id = @Id FOR UPDATE", new { Id = seeded.Id }, blockerTransaction);
        await blocker.ExecuteAsync("""
            UPDATE tags
            SET name = 'Renamed', normalized_name = 'RENAMED', version = 6, updated_at = @RenamedAt
            WHERE id = @Id
            """, new { Id = seeded.Id, RenamedAt = renamedAt }, blockerTransaction);
        await using var scope = database.CreateScope();

        var first = FolderRepositoryAssertions.RequireSuccess(
            await scope.Tags.ReadAsync(FolderRepositoryTestDatabase.SpaceId, seeded.PublicId)
                .WaitAsync(FolderRepositoryTestDatabase.Timeout));

        Assert.Multiple(() =>
        {
            Assert.That(first, Is.Not.Null);
            Assert.That(first!.Name, Is.EqualTo("Original"));
            Assert.That(first.NormalizedName, Is.EqualTo("ORIGINAL"));
            Assert.That(first.Version, Is.EqualTo(5));
            Assert.That(scope.Context.ChangeTracker.Entries(), Is.Empty);
        });

        await blockerTransaction.CommitAsync();

        var second = FolderRepositoryAssertions.RequireSuccess(
            await scope.Tags.ReadAsync(FolderRepositoryTestDatabase.SpaceId, seeded.PublicId));
        Assert.Multiple(() =>
        {
            Assert.That(second, Is.Not.Null);
            Assert.That(second!.Name, Is.EqualTo("Renamed"));
            Assert.That(second.NormalizedName, Is.EqualTo("RENAMED"));
            Assert.That(second.Version, Is.EqualTo(6));
            Assert.That(second.UpdatedAt, Is.EqualTo(renamedAt));
            Assert.That(second, Is.Not.SameAs(first));
            Assert.That(first!.Name, Is.EqualTo("Original"));
            Assert.That(first.Version, Is.EqualTo(5));
            Assert.That(scope.Context.ChangeTracker.Entries(), Is.Empty);
        });
    }

    [Test]
    public async Task ReadAsync_RP_49_DB_04_WithInvalidAutoTagKeyInStorage_ShouldPropagateArgumentException()
    {
        var seeded = await data!.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "Image");
        await using (var sql = await database!.OpenConnectionAsync())
        {
            await sql.ExecuteAsync(
                "UPDATE tags SET auto_tag_key = 'MAGIKA:IMAGE' WHERE id = @Id", new { Id = seeded.Id });
        }

        await using var scope = database.CreateScope();

        Assert.ThrowsAsync<ArgumentException>(
            () => scope.Tags.ReadAsync(FolderRepositoryTestDatabase.SpaceId, seeded.PublicId));
    }

    [Test]
    public async Task ReadForUpdateAsync_RP_50_DB_01_WithoutActiveTransaction_ShouldPropagateInvalidOperationException()
    {
        var seeded = await data!.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "Tag");
        await using var scope = database!.CreateScope();
        Assert.That(scope.Context.Database.CurrentTransaction, Is.Null);

        Assert.ThrowsAsync<InvalidOperationException>(
            () => scope.Tags.ReadForUpdateAsync(FolderRepositoryTestDatabase.SpaceId, [seeded.PublicId]));
    }

    [Test]
    public async Task ReadForUpdateAsync_RP_50_DB_02_WithMixedPublicIds_ShouldLockRequestedRowsInInternalIdOrder()
    {
        var t1 = await data!.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "T1", id: 1);
        var t2CreatedAt = FolderRepositoryTestDatabase.CreatedAt.AddMinutes(1);
        var t2DeletedAt = FolderRepositoryTestDatabase.CreatedAt.AddMinutes(30);
        var t2 = await data.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            "T2",
            status: TagStatus.Deleted,
            createdByUserId: null,
            autoTagKey: TagRepositoryTestData.CodeKey,
            version: 3,
            createdAt: t2CreatedAt,
            updatedAt: FolderRepositoryTestDatabase.CreatedAt.AddHours(1),
            deletedAt: t2DeletedAt,
            id: 2);
        var t3 = await data.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "T3", id: 3);
        var t4 = await data.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "T4", id: 4);
        var foreign = await data.InsertTagAsync(FolderRepositoryTestDatabase.OtherSpaceId, "X");
        var missing = Guid.CreateVersion7();
        await using var sql = await database!.OpenConnectionAsync();
        var t2Row = await data.ReadTagAsync(sql, t2.Id);
        await using var scopeA = database.CreateScope();
        await using var transactionA = await scopeA.Context.Database.BeginTransactionAsync();

        var first = FolderRepositoryAssertions.RequireSuccess(await scopeA.Tags.ReadForUpdateAsync(
            FolderRepositoryTestDatabase.SpaceId,
            [t3.PublicId, foreign.PublicId, t2.PublicId, missing, t1.PublicId]));

        Assert.That(first.Select(tag => tag.Id), Is.EqualTo(new[] { t1.Id, t2.Id, t3.Id }));
        TagRepositoryTestData.AssertTagMatchesRow(first[1], t2Row);

        await using (var competitor = await database.OpenConnectionAsync())
        await using (var competitorTransaction = await competitor.BeginTransactionAsync())
        {
            var t4Lock = await TagRepositoryLocking.TryLockAsync(competitor, t4.Id, TagLockProbe.Update, competitorTransaction);
            var foreignLock = await TagRepositoryLocking.TryLockAsync(
                competitor, foreign.Id, TagLockProbe.Update, competitorTransaction);
            Assert.Multiple(() =>
            {
                Assert.That(t4Lock, Is.Null);
                Assert.That(foreignLock, Is.Null);
            });
            await competitorTransaction.CommitAsync();
        }

        FolderRepositoryAssertions.AssertSuccess(first[0].Rename("Memory only", FolderRepositoryTestDatabase.CreatedAt.AddHours(3)));
        var reread = FolderRepositoryAssertions.RequireSuccess(
            await scopeA.Tags.ReadForUpdateAsync(FolderRepositoryTestDatabase.SpaceId, [t1.PublicId]));
        var empty = FolderRepositoryAssertions.RequireSuccess(
            await scopeA.Tags.ReadForUpdateAsync(FolderRepositoryTestDatabase.SpaceId, [foreign.PublicId, missing]));

        Assert.Multiple(() =>
        {
            Assert.That(reread, Has.Count.EqualTo(1));
            Assert.That(reread[0].Id, Is.EqualTo(t1.Id));
            Assert.That(reread[0].Name, Is.EqualTo("T1"));
            Assert.That(reread[0], Is.Not.SameAs(first[0]));
            Assert.That(empty, Is.Empty);
        });
        await transactionA.RollbackAsync();
        await using var verification = await database.OpenConnectionAsync();
        Assert.That((await data.ReadTagAsync(verification, t1.Id)).Name, Is.EqualTo("T1"));
    }

    [Test]
    public async Task ReadForUpdateAsync_RP_50_DB_03_WhileUpdateLockHeld_ShouldAllowKeyShareAndBlockShareWaiter()
    {
        var seeded = await data!.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "T");
        await using var holderScope = database!.CreateScope();
        await using var holderTransaction = await holderScope.Context.Database.BeginTransactionAsync();
        var holderPid = await holderScope.GetBackendPidAsync();
        var locked = FolderRepositoryAssertions.RequireSuccess(
            await holderScope.Tags.ReadForUpdateAsync(FolderRepositoryTestDatabase.SpaceId, [seeded.PublicId]));
        Assert.That(locked.Select(tag => tag.Id), Is.EqualTo(new[] { seeded.Id }));

        await using (var keyShare = await database.OpenConnectionAsync())
        await using (var keyShareTransaction = await keyShare.BeginTransactionAsync())
        {
            var acquired = await TagRepositoryLocking.TryLockAsync(
                keyShare, seeded.Id, TagLockProbe.KeyShare, keyShareTransaction).WaitAsync(FolderRepositoryTestDatabase.Timeout);
            Assert.That(acquired, Is.Null);
            await keyShareTransaction.CommitAsync();
        }

        await using var waiterScope = database.CreateScope();
        await using var waiter = await TagRepositoryLocking.StartWaiterAsync(
            waiterScope,
            ct => waiterScope.Tags.ReadActiveForShareAsync(FolderRepositoryTestDatabase.SpaceId, [seeded.PublicId], ct));
        await using var observer = await database.OpenConnectionAsync();

        await TagRepositoryLocking.WaitUntilBlockedByAsync(observer, waiter, holderPid);
        Assert.That(waiter.Call.IsCompleted, Is.False);

        await holderTransaction.RollbackAsync();

        var shared = FolderRepositoryAssertions.RequireSuccess(
            await waiter.Call.WaitAsync(FolderRepositoryTestDatabase.Timeout));
        Assert.Multiple(() =>
        {
            Assert.That(shared, Has.Count.EqualTo(1));
            Assert.That(shared[0].Id, Is.EqualTo(seeded.Id));
            Assert.That(shared[0].Status, Is.EqualTo(TagStatus.Active));
        });
        await waiter.CommitAsync();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ReadForUpdateAsync_RP_50_DB_04_WithReversedRequestOrder_ShouldLockInternalIdOrderBeforeWaiting(
        bool useSharedReader)
    {
        var firstPublicId = Guid.Parse("00000000-0000-7000-8000-000000000013");
        var secondPublicId = Guid.Parse("00000000-0000-7000-8000-000000000011");
        var t1 = await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId, "T1", id: 1, publicId: firstPublicId);
        var t2 = await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId, "T2", id: 2, publicId: secondPublicId);
        await using var holderScope = database!.CreateScope();
        await using var holderTransaction = await holderScope.Context.Database.BeginTransactionAsync();
        var holderPid = await holderScope.GetBackendPidAsync();
        var held = FolderRepositoryAssertions.RequireSuccess(
            await holderScope.Tags.ReadForUpdateAsync(FolderRepositoryTestDatabase.SpaceId, [t2.PublicId]));
        Assert.That(held.Select(tag => tag.Id), Is.EqualTo(new[] { t2.Id }));

        await using var waiterScope = database.CreateScope();
        await using var waiter = await TagRepositoryLocking.StartWaiterAsync(
            waiterScope,
            ct => useSharedReader
                ? waiterScope.Tags.ReadActiveForShareAsync(
                    FolderRepositoryTestDatabase.SpaceId, [t2.PublicId, t1.PublicId], ct)
                : waiterScope.Tags.ReadForUpdateAsync(
                    FolderRepositoryTestDatabase.SpaceId, [t2.PublicId, t1.PublicId], ct));
        await using var observer = await database.OpenConnectionAsync();
        await TagRepositoryLocking.WaitUntilBlockedByAsync(observer, waiter, holderPid);

        await using (var prober = await database.OpenConnectionAsync())
        await using (var proberTransaction = await prober.BeginTransactionAsync())
        {
            var probed = await TagRepositoryLocking.TryLockAsync(
                prober, t1.Id, TagLockProbe.NoKeyUpdate, proberTransaction).WaitAsync(FolderRepositoryTestDatabase.Timeout);
            Assert.That(probed, Is.EqualTo(TagRepositoryLocking.LockNotAvailable));
            await proberTransaction.RollbackAsync();
        }

        await holderTransaction.CommitAsync();

        var result = FolderRepositoryAssertions.RequireSuccess(
            await waiter.Call.WaitAsync(FolderRepositoryTestDatabase.Timeout));
        Assert.That(result.Select(tag => tag.Id), Is.EqualTo(new[] { t1.Id, t2.Id }));
        await waiter.CommitAsync();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ReadForUpdateAsync_RP_50_DB_05_WithConcurrentOverlappingRequests_ShouldNotDeadlock(bool useSharedReader)
    {
        var t1 = await data!.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "T1", id: 1);
        var t2 = await data.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "T2", id: 2);
        var t3 = await data.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "T3", id: 3);
        await using var firstScope = database!.CreateScope();
        await using var secondScope = database.CreateScope();
        await using var firstTransaction = await firstScope.Context.Database.BeginTransactionAsync();
        await using var secondTransaction = await secondScope.Context.Database.BeginTransactionAsync();

        var firstCall = firstScope.Tags.ReadForUpdateAsync(
            FolderRepositoryTestDatabase.SpaceId, [t3.PublicId, t2.PublicId, t1.PublicId]);
        var secondCall = useSharedReader
            ? secondScope.Tags.ReadActiveForShareAsync(
                FolderRepositoryTestDatabase.SpaceId, [t1.PublicId, t2.PublicId, t3.PublicId])
            : secondScope.Tags.ReadForUpdateAsync(
                FolderRepositoryTestDatabase.SpaceId, [t1.PublicId, t2.PublicId, t3.PublicId]);

        var completed = await Task.WhenAny(firstCall, secondCall).WaitAsync(FolderRepositoryTestDatabase.Timeout);
        if (completed == firstCall)
        {
            var first = FolderRepositoryAssertions.RequireSuccess(
                await firstCall.WaitAsync(FolderRepositoryTestDatabase.Timeout));
            await firstTransaction.CommitAsync();
            var second = FolderRepositoryAssertions.RequireSuccess(
                await secondCall.WaitAsync(FolderRepositoryTestDatabase.Timeout));
            await secondTransaction.CommitAsync();
            Assert.That(first.Select(tag => tag.Id), Is.EqualTo(new[] { t1.Id, t2.Id, t3.Id }));
            Assert.That(second.Select(tag => tag.Id), Is.EqualTo(new[] { t1.Id, t2.Id, t3.Id }));
        }
        else
        {
            var second = FolderRepositoryAssertions.RequireSuccess(
                await secondCall.WaitAsync(FolderRepositoryTestDatabase.Timeout));
            await secondTransaction.CommitAsync();
            var first = FolderRepositoryAssertions.RequireSuccess(
                await firstCall.WaitAsync(FolderRepositoryTestDatabase.Timeout));
            await firstTransaction.CommitAsync();
            Assert.That(first.Select(tag => tag.Id), Is.EqualTo(new[] { t1.Id, t2.Id, t3.Id }));
            Assert.That(second.Select(tag => tag.Id), Is.EqualTo(new[] { t1.Id, t2.Id, t3.Id }));
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ReadForUpdateAsync_RP_50_DB_06_WhenWaitingReaderIsCancelledOrTerminated_ShouldPropagateContracts(
        bool terminateSession)
    {
        var seeded = await data!.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "T");
        await using var holderScope = database!.CreateScope();
        await using var holderTransaction = await holderScope.Context.Database.BeginTransactionAsync();
        var holderPid = await holderScope.GetBackendPidAsync();
        FolderRepositoryAssertions.AssertSuccess(
            await holderScope.Tags.ReadForUpdateAsync(FolderRepositoryTestDatabase.SpaceId, [seeded.PublicId]));
        await using var waiterScope = database.CreateScope();
        using var cancellation = new CancellationTokenSource();
        await using var waiter = await TagRepositoryLocking.StartWaiterAsync(
            waiterScope,
            ct => waiterScope.Tags.ReadForUpdateAsync(
                FolderRepositoryTestDatabase.SpaceId,
                [seeded.PublicId],
                terminateSession ? ct : cancellation.Token));
        await using var observer = await database.OpenConnectionAsync();
        var waiterPid = await TagRepositoryLocking.WaitUntilBlockedByAsync(observer, waiter, holderPid);

        if (terminateSession)
        {
            Assert.That(await TagRepositoryLocking.TerminateSessionAsync(observer, waiterPid), Is.True);

            var failed = await waiter.Call.WaitAsync(FolderRepositoryTestDatabase.Timeout);

            FolderRepositoryAssertions.AssertErrorCode(failed, ErrorCodes.Common.DependencyUnavailable);
        }
        else
        {
            cancellation.Cancel();

            try
            {
                await waiter.Call.WaitAsync(FolderRepositoryTestDatabase.Timeout);
                Assert.Fail("The cancelled reader completed instead of propagating cancellation.");
            }
            catch (OperationCanceledException)
            {
                // Expected cancellation propagation.
            }
        }

        await holderTransaction.RollbackAsync();
    }

    [Test]
    public async Task ReadActiveForShareAsync_RP_51_DB_01_WithoutActiveTransaction_ShouldPropagateInvalidOperationException()
    {
        var seeded = await data!.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "T");
        await using var scope = database!.CreateScope();
        Assert.That(scope.Context.Database.CurrentTransaction, Is.Null);

        Assert.ThrowsAsync<InvalidOperationException>(
            () => scope.Tags.ReadActiveForShareAsync(FolderRepositoryTestDatabase.SpaceId, [seeded.PublicId]));
    }

    [Test]
    public async Task ReadActiveForShareAsync_RP_51_DB_02_WithMixedPublicIds_ShouldReturnOnlySpaceActiveIdsInOrder()
    {
        var t1 = await data!.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "T1", id: 1);
        var t2 = await data.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "T2", id: 2);
        var deleted = await data.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId, "D", status: TagStatus.Deleted, id: 3);
        var t3 = await data.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "T3", id: 4);
        var foreign = await data.InsertTagAsync(FolderRepositoryTestDatabase.OtherSpaceId, "X");
        var missing = Guid.CreateVersion7();
        await using var sql = await database!.OpenConnectionAsync();
        var rows = await data.ReadTagsAsync(sql, FolderRepositoryTestDatabase.SpaceId);
        await using var scope = database.CreateScope();
        await using var transaction = await scope.Context.Database.BeginTransactionAsync();

        var first = FolderRepositoryAssertions.RequireSuccess(await scope.Tags.ReadActiveForShareAsync(
            FolderRepositoryTestDatabase.SpaceId,
            [t2.PublicId, deleted.PublicId, foreign.PublicId, missing, t1.PublicId]));
        var emptySet = FolderRepositoryAssertions.RequireSuccess(
            await scope.Tags.ReadActiveForShareAsync(FolderRepositoryTestDatabase.SpaceId, []));
        var nonActive = FolderRepositoryAssertions.RequireSuccess(
            await scope.Tags.ReadActiveForShareAsync(
                FolderRepositoryTestDatabase.SpaceId, [deleted.PublicId, foreign.PublicId]));

        Assert.Multiple(() =>
        {
            Assert.That(first.Select(tag => tag.Id), Is.EqualTo(new[] { t1.Id, t2.Id }));
            Assert.That(emptySet, Is.Empty);
            Assert.That(nonActive, Is.Empty);
        });
        foreach (var tag in first)
        {
            TagRepositoryTestData.AssertTagMatchesRow(tag, rows.Single(row => row.Id == tag.Id));
        }

        await using (var competitor = await database.OpenConnectionAsync())
        await using (var competitorTransaction = await competitor.BeginTransactionAsync())
        {
            var deletedLock = await TagRepositoryLocking.TryLockAsync(
                competitor, deleted.Id, TagLockProbe.Update, competitorTransaction);
            var foreignLock = await TagRepositoryLocking.TryLockAsync(
                competitor, foreign.Id, TagLockProbe.Update, competitorTransaction);
            var unrequestedLock = await TagRepositoryLocking.TryLockAsync(
                competitor, t3.Id, TagLockProbe.Update, competitorTransaction);
            Assert.Multiple(() =>
            {
                Assert.That(deletedLock, Is.Null);
                Assert.That(foreignLock, Is.Null);
                Assert.That(unrequestedLock, Is.Null);
            });
            await competitorTransaction.CommitAsync();
        }

        await transaction.RollbackAsync();
    }

    [Test]
    public async Task ReadActiveForShareAsync_RP_51_DB_03_WhileSharedLockHeld_ShouldAllowSharedReaderAndBlockUpdateReader()
    {
        var seeded = await data!.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "T");
        await using var holderScope = database!.CreateScope();
        await using var holderTransaction = await holderScope.Context.Database.BeginTransactionAsync();
        var holderPid = await holderScope.GetBackendPidAsync();
        var held = FolderRepositoryAssertions.RequireSuccess(
            await holderScope.Tags.ReadActiveForShareAsync(FolderRepositoryTestDatabase.SpaceId, [seeded.PublicId]));
        Assert.That(held.Select(tag => tag.Id), Is.EqualTo(new[] { seeded.Id }));

        await using var sharedScope = database.CreateScope();
        await using var sharedTransaction = await sharedScope.Context.Database.BeginTransactionAsync();
        var shared = FolderRepositoryAssertions.RequireSuccess(
            await sharedScope.Tags.ReadActiveForShareAsync(FolderRepositoryTestDatabase.SpaceId, [seeded.PublicId])
                .WaitAsync(FolderRepositoryTestDatabase.Timeout));
        Assert.That(shared.Select(tag => tag.Id), Is.EqualTo(new[] { seeded.Id }));
        Assert.That(shared[0].Status, Is.EqualTo(TagStatus.Active));
        await sharedTransaction.CommitAsync();

        await using var waiterScope = database.CreateScope();
        await using var waiter = await TagRepositoryLocking.StartWaiterAsync(
            waiterScope,
            ct => waiterScope.Tags.ReadForUpdateAsync(FolderRepositoryTestDatabase.SpaceId, [seeded.PublicId], ct));
        await using var observer = await database.OpenConnectionAsync();
        await TagRepositoryLocking.WaitUntilBlockedByAsync(observer, waiter, holderPid);
        Assert.That(waiter.Call.IsCompleted, Is.False);

        await holderTransaction.CommitAsync();

        var updated = FolderRepositoryAssertions.RequireSuccess(
            await waiter.Call.WaitAsync(FolderRepositoryTestDatabase.Timeout));
        Assert.That(updated.Select(tag => tag.Id), Is.EqualTo(new[] { seeded.Id }));
        await waiter.CommitAsync();
    }

    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public async Task ReadActiveForShareAsync_RP_51_DB_04_AfterDeleteOrMergeOutcome_ShouldRecheckStateAfterWaiting(
        bool merge,
        bool rollback)
    {
        var t = await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            "T",
            version: 5,
            createdAt: FolderRepositoryTestDatabase.CreatedAt,
            updatedAt: FolderRepositoryTestDatabase.CreatedAt);
        var u = await data.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            "U",
            version: 7,
            createdAt: FolderRepositoryTestDatabase.CreatedAt,
            updatedAt: FolderRepositoryTestDatabase.CreatedAt);
        var changedAt = FolderRepositoryTestDatabase.CreatedAt.AddHours(1);
        await using var holderScope = database!.CreateScope();
        await using var holderTransaction = await holderScope.Context.Database.BeginTransactionAsync();
        var holderPid = await holderScope.GetBackendPidAsync();
        var requested = merge ? new[] { t.PublicId, u.PublicId } : [t.PublicId];
        var locked = FolderRepositoryAssertions.RequireSuccess(
            await holderScope.Tags.ReadForUpdateAsync(FolderRepositoryTestDatabase.SpaceId, requested));
        var lockedT = locked.Single(tag => tag.Id == t.Id);
        var lockedU = merge ? locked.Single(tag => tag.Id == u.Id) : null;

        await using var waiterScope = database.CreateScope();
        await using var waiter = await TagRepositoryLocking.StartWaiterAsync(
            waiterScope,
            ct => waiterScope.Tags.ReadActiveForShareAsync(FolderRepositoryTestDatabase.SpaceId, [t.PublicId], ct));
        await using var observer = await database.OpenConnectionAsync();
        await TagRepositoryLocking.WaitUntilBlockedByAsync(observer, waiter, holderPid);

        FolderRepositoryAssertions.AssertSuccess(
            merge ? lockedT.MergeInto(lockedU!, changedAt) : lockedT.Delete(changedAt));
        FolderRepositoryAssertions.AssertSuccess(
            await holderScope.TagWriter.UpdateAsync(lockedT, expectedVersion: 5));
        FolderRepositoryAssertions.AssertSuccess(await holderScope.UnitOfWork.SaveChangesAsync());

        if (rollback)
        {
            await holderTransaction.RollbackAsync();
        }
        else
        {
            await holderTransaction.CommitAsync();
        }

        var shared = FolderRepositoryAssertions.RequireSuccess(
            await waiter.Call.WaitAsync(FolderRepositoryTestDatabase.Timeout));
        await waiter.CommitAsync();

        await using var sql = await database.OpenConnectionAsync();
        var tRow = await data.ReadTagAsync(sql, t.Id);
        var uRow = await data.ReadTagAsync(sql, u.Id);
        if (rollback)
        {
            Assert.Multiple(() =>
            {
                Assert.That(shared, Has.Count.EqualTo(1));
                Assert.That(shared[0].Id, Is.EqualTo(t.Id));
                Assert.That(shared[0].Version, Is.EqualTo(5));
                Assert.That(shared[0].Status, Is.EqualTo(TagStatus.Active));
                Assert.That(tRow.Status, Is.EqualTo(FolderRepositoryTestDatabase.ToLabel(TagStatus.Active)));
                Assert.That(tRow.Version, Is.EqualTo(5));
                Assert.That(tRow.DeletedAt, Is.Null);
                Assert.That(uRow.Version, Is.EqualTo(7));
            });
        }
        else
        {
            Assert.Multiple(() =>
            {
                Assert.That(shared, Is.Empty);
                Assert.That(tRow.Status, Is.EqualTo(FolderRepositoryTestDatabase.ToLabel(TagStatus.Deleted)));
                Assert.That(tRow.Version, Is.EqualTo(6));
                Assert.That(tRow.DeletedAt, Is.EqualTo(changedAt));
                Assert.That(tRow.UpdatedAt, Is.EqualTo(changedAt));
                Assert.That(uRow.Status, Is.EqualTo(FolderRepositoryTestDatabase.ToLabel(TagStatus.Active)));
                Assert.That(uRow.Version, Is.EqualTo(7));
            });
        }
    }

    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public async Task ReadActiveForShareAsync_RP_51_DB_04_ReaderOnlyCompanion_ShouldRecheckStateAfterWaiting(
        bool merge,
        bool rollback)
    {
        var t = await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            "T",
            version: 5,
            createdAt: FolderRepositoryTestDatabase.CreatedAt,
            updatedAt: FolderRepositoryTestDatabase.CreatedAt);
        var u = await data.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            "U",
            version: 7,
            createdAt: FolderRepositoryTestDatabase.CreatedAt,
            updatedAt: FolderRepositoryTestDatabase.CreatedAt);
        var changedAt = FolderRepositoryTestDatabase.CreatedAt.AddHours(1);
        await using var holderScope = database!.CreateScope();
        await using var holderTransaction = await holderScope.Context.Database.BeginTransactionAsync();
        var holderPid = await holderScope.GetBackendPidAsync();
        var requested = merge ? new[] { t.PublicId, u.PublicId } : [t.PublicId];
        var locked = FolderRepositoryAssertions.RequireSuccess(
            await holderScope.Tags.ReadForUpdateAsync(FolderRepositoryTestDatabase.SpaceId, requested));
        var lockedT = locked.Single(tag => tag.Id == t.Id);
        var lockedU = merge ? locked.Single(tag => tag.Id == u.Id) : null;

        await using var waiterScope = database.CreateScope();
        await using var waiter = await TagRepositoryLocking.StartWaiterAsync(
            waiterScope,
            ct => waiterScope.Tags.ReadActiveForShareAsync(FolderRepositoryTestDatabase.SpaceId, [t.PublicId], ct));
        await using var observer = await database.OpenConnectionAsync();
        await TagRepositoryLocking.WaitUntilBlockedByAsync(observer, waiter, holderPid);

        FolderRepositoryAssertions.AssertSuccess(
            merge ? lockedT.MergeInto(lockedU!, changedAt) : lockedT.Delete(changedAt));
        Assert.That(await data.UpdateTagInScopeAsync(holderScope, lockedT, expectedVersion: 5), Is.EqualTo(1));

        if (rollback)
        {
            await holderTransaction.RollbackAsync();
        }
        else
        {
            await holderTransaction.CommitAsync();
        }

        var shared = FolderRepositoryAssertions.RequireSuccess(
            await waiter.Call.WaitAsync(FolderRepositoryTestDatabase.Timeout));
        await waiter.CommitAsync();

        await using var sql = await database.OpenConnectionAsync();
        var tRow = await data.ReadTagAsync(sql, t.Id);
        var uRow = await data.ReadTagAsync(sql, u.Id);
        if (rollback)
        {
            Assert.Multiple(() =>
            {
                Assert.That(shared, Has.Count.EqualTo(1));
                Assert.That(shared[0].Id, Is.EqualTo(t.Id));
                Assert.That(shared[0].Version, Is.EqualTo(5));
                Assert.That(shared[0].Status, Is.EqualTo(TagStatus.Active));
                Assert.That(tRow.Status, Is.EqualTo(FolderRepositoryTestDatabase.ToLabel(TagStatus.Active)));
                Assert.That(tRow.Version, Is.EqualTo(5));
                Assert.That(tRow.DeletedAt, Is.Null);
                Assert.That(uRow.Version, Is.EqualTo(7));
            });
        }
        else
        {
            Assert.Multiple(() =>
            {
                Assert.That(shared, Is.Empty);
                Assert.That(tRow.Status, Is.EqualTo(FolderRepositoryTestDatabase.ToLabel(TagStatus.Deleted)));
                Assert.That(tRow.Version, Is.EqualTo(6));
                Assert.That(tRow.DeletedAt, Is.EqualTo(changedAt));
                Assert.That(tRow.UpdatedAt, Is.EqualTo(changedAt));
                Assert.That(uRow.Status, Is.EqualTo(FolderRepositoryTestDatabase.ToLabel(TagStatus.Active)));
                Assert.That(uRow.Version, Is.EqualTo(7));
            });
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ReadActiveForShareAsync_RP_51_DB_05_AfterSharedLockHolderCommitsLink_ShouldBulkUpdateNewLink(
        bool merge)
    {
        var t = await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            "T",
            createdAt: FolderRepositoryTestDatabase.CreatedAt,
            updatedAt: FolderRepositoryTestDatabase.CreatedAt);
        var u = await data.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            "U",
            createdAt: FolderRepositoryTestDatabase.CreatedAt,
            updatedAt: FolderRepositoryTestDatabase.CreatedAt);
        var file = await database!.InsertFileAsync(database.MountId, null, "File", version: 5);
        var markTime = FolderRepositoryTestDatabase.UpdatedAt.AddMinutes(30);
        var deletedAt = markTime.AddMinutes(30);
        await using var holderScope = database.CreateScope();
        await using var holderTransaction = await holderScope.Context.Database.BeginTransactionAsync();
        var holderPid = await holderScope.GetBackendPidAsync();
        var heldTag = FolderRepositoryAssertions.RequireSuccess(
            await holderScope.Tags.ReadActiveForShareAsync(FolderRepositoryTestDatabase.SpaceId, [t.PublicId])).Single();

        await using var waiterScope = database.CreateScope();
        await using var waiter = await TagRepositoryLocking.StartWaiterAsync(
            waiterScope,
            ct => waiterScope.Tags.ReadForUpdateAsync(
                FolderRepositoryTestDatabase.SpaceId,
                merge ? [t.PublicId, u.PublicId] : [t.PublicId],
                ct));
        await using var observer = await database.OpenConnectionAsync();
        await TagRepositoryLocking.WaitUntilBlockedByAsync(observer, waiter, holderPid);

        var fileSnapshot = FolderRepositoryAssertions.RequireSuccess(
            await holderScope.FileReader.ReadAsync(database.MountId, file.PublicId!.Value));
        Assert.That(fileSnapshot, Is.Not.Null);
        FolderRepositoryAssertions.AssertSuccess(fileSnapshot!.File.MarkTagsChanged(markTime));
        var newLink = FileTag.Reconstitute(
            0,
            FolderRepositoryTestDatabase.SpaceId,
            database.MountId,
            file.Id,
            heldTag.Id,
            FolderRepositoryTestDatabase.UserId,
            markTime,
            deletedAt: null);
        FolderRepositoryAssertions.AssertSuccess(await holderScope.FileTagWriter.AddAsync(newLink));
        FolderRepositoryAssertions.AssertSuccess(
            await holderScope.FileWriter.UpdateAsync(fileSnapshot.File, expectedVersion: 5));
        FolderRepositoryAssertions.AssertSuccess(await holderScope.UnitOfWork.SaveChangesAsync());
        await holderTransaction.CommitAsync();

        var locked = FolderRepositoryAssertions.RequireSuccess(
            await waiter.Call.WaitAsync(FolderRepositoryTestDatabase.Timeout));
        var originalLinkId = await observer.QuerySingleAsync<long>(
            "SELECT id FROM file_tags WHERE file_id = @FileId", new { FileId = file.Id });

        var lockedT = locked.Single(tag => tag.Id == t.Id);
        var lockedU = merge ? locked.Single(tag => tag.Id == u.Id) : null;
        var observedVersion = lockedT.Version;
        FolderRepositoryAssertions.AssertSuccess(
            merge ? lockedT.MergeInto(lockedU!, deletedAt) : lockedT.Delete(deletedAt));
        FolderRepositoryAssertions.AssertSuccess(
            merge
                ? await waiterScope.FileTagWriter.MergeByTagAsync(t.Id, u.Id, deletedAt)
                : await waiterScope.FileTagWriter.RemoveByTagAsync(t.Id, deletedAt));
        FolderRepositoryAssertions.AssertSuccess(
            await waiterScope.TagWriter.UpdateAsync(lockedT, expectedVersion: observedVersion));
        FolderRepositoryAssertions.AssertSuccess(await waiterScope.UnitOfWork.SaveChangesAsync());
        await waiter.CommitAsync();

        await using var sql = await database.OpenConnectionAsync();
        var links = await data.ReadFileTagsAsync(sql, file.Id);
        var liveLinks = links.Where(link => link.DeletedAt is null).ToArray();
        var fileState = await data.ReadFileVersionAsync(sql, file.Id);
        var tRow = await data.ReadTagAsync(sql, t.Id);
        var uRow = await data.ReadTagAsync(sql, u.Id);
        Assert.Multiple(() =>
        {
            Assert.That(fileState.Version, Is.EqualTo(6));
            Assert.That(fileState.UpdatedAt, Is.EqualTo(markTime));
            Assert.That(tRow.Status, Is.EqualTo(FolderRepositoryTestDatabase.ToLabel(TagStatus.Deleted)));
            Assert.That(tRow.Version, Is.EqualTo(2));
            Assert.That(tRow.DeletedAt, Is.EqualTo(deletedAt));
            Assert.That(uRow.Status, Is.EqualTo(FolderRepositoryTestDatabase.ToLabel(TagStatus.Active)));
            Assert.That(uRow.Version, Is.EqualTo(1));
            Assert.That(links, Has.Count.EqualTo(1));
            Assert.That(links[0].Id, Is.EqualTo(originalLinkId));
            Assert.That(links[0].CreatedByUserId, Is.EqualTo(FolderRepositoryTestDatabase.UserId));
            Assert.That(links[0].CreatedAt, Is.EqualTo(markTime));
        });
        if (merge)
        {
            Assert.Multiple(() =>
            {
                Assert.That(liveLinks, Has.Length.EqualTo(1));
                Assert.That(liveLinks[0].TagId, Is.EqualTo(u.Id));
                Assert.That(liveLinks[0].DeletedAt, Is.Null);
                Assert.That(links.Any(link => link.TagId == t.Id && link.DeletedAt is null), Is.False);
            });
        }
        else
        {
            Assert.Multiple(() =>
            {
                Assert.That(liveLinks, Is.Empty);
                Assert.That(links[0].TagId, Is.EqualTo(t.Id));
                Assert.That(links[0].DeletedAt, Is.EqualTo(deletedAt));
                Assert.That(links.Any(link => link.TagId == t.Id && link.DeletedAt is null), Is.False);
            });
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ReadActiveForShareAsync_RP_51_DB_05_ReaderOnlyCompanion_ShouldIncludeCommittedLinkInLaterMutation(
        bool merge)
    {
        var t = await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            "T",
            createdAt: FolderRepositoryTestDatabase.CreatedAt,
            updatedAt: FolderRepositoryTestDatabase.CreatedAt);
        var u = await data.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            "U",
            createdAt: FolderRepositoryTestDatabase.CreatedAt,
            updatedAt: FolderRepositoryTestDatabase.CreatedAt);
        var file = await database!.InsertFileAsync(database.MountId, null, "File", version: 5);
        var markTime = FolderRepositoryTestDatabase.UpdatedAt.AddMinutes(30);
        var deletedAt = markTime.AddMinutes(30);
        await using var holderScope = database.CreateScope();
        await using var holderTransaction = await holderScope.Context.Database.BeginTransactionAsync();
        var holderPid = await holderScope.GetBackendPidAsync();
        var heldTag = FolderRepositoryAssertions.RequireSuccess(
            await holderScope.Tags.ReadActiveForShareAsync(FolderRepositoryTestDatabase.SpaceId, [t.PublicId])).Single();

        await using var waiterScope = database.CreateScope();
        await using var waiter = await TagRepositoryLocking.StartWaiterAsync(
            waiterScope,
            ct => waiterScope.Tags.ReadForUpdateAsync(
                FolderRepositoryTestDatabase.SpaceId,
                merge ? [t.PublicId, u.PublicId] : [t.PublicId],
                ct));
        await using var observer = await database.OpenConnectionAsync();
        await TagRepositoryLocking.WaitUntilBlockedByAsync(observer, waiter, holderPid);

        var fileSnapshot = FolderRepositoryAssertions.RequireSuccess(
            await holderScope.FileReader.ReadAsync(database.MountId, file.PublicId!.Value));
        Assert.That(fileSnapshot, Is.Not.Null);
        FolderRepositoryAssertions.AssertSuccess(fileSnapshot!.File.MarkTagsChanged(markTime));
        var newLink = FileTag.Reconstitute(
            0,
            FolderRepositoryTestDatabase.SpaceId,
            database.MountId,
            file.Id,
            heldTag.Id,
            FolderRepositoryTestDatabase.UserId,
            markTime,
            deletedAt: null);
        Assert.That(await holderScope.ExecuteSqlAsync("""
            INSERT INTO file_tags
                (space_id, mount_id, file_id, tag_id, created_by_user_id, created_at, deleted_at)
            VALUES
                (@SpaceId, @MountId, @FileId, @TagId, @CreatedByUserId, @CreatedAt, @DeletedAt)
            """, new
        {
            newLink.SpaceId,
            newLink.MountId,
            newLink.FileId,
            newLink.TagId,
            newLink.CreatedByUserId,
            newLink.CreatedAt,
            newLink.DeletedAt,
        }), Is.EqualTo(1));
        Assert.That(await holderScope.ExecuteSqlAsync("""
            UPDATE directory_entries
            SET version = @Version, updated_at = @UpdatedAt
            WHERE id = @FileId AND version = @ExpectedVersion
            """, new
        {
            FileId = file.Id,
            fileSnapshot.File.Version,
            fileSnapshot.File.UpdatedAt,
            ExpectedVersion = 5,
        }), Is.EqualTo(1));
        await holderTransaction.CommitAsync();

        var locked = FolderRepositoryAssertions.RequireSuccess(
            await waiter.Call.WaitAsync(FolderRepositoryTestDatabase.Timeout));
        var originalLinkId = await observer.QuerySingleAsync<long>(
            "SELECT id FROM file_tags WHERE file_id = @FileId", new { FileId = file.Id });

        var lockedT = locked.Single(tag => tag.Id == t.Id);
        var lockedU = merge ? locked.Single(tag => tag.Id == u.Id) : null;
        var observedVersion = lockedT.Version;
        FolderRepositoryAssertions.AssertSuccess(
            merge ? lockedT.MergeInto(lockedU!, deletedAt) : lockedT.Delete(deletedAt));
        var changedLinks = merge
            ? await waiterScope.ExecuteSqlAsync("""
                UPDATE file_tags
                SET tag_id = @TargetTagId
                WHERE tag_id = @SourceTagId AND deleted_at IS NULL
                """, new { TargetTagId = lockedU!.Id, SourceTagId = t.Id })
            : await waiterScope.ExecuteSqlAsync("""
                UPDATE file_tags
                SET deleted_at = @DeletedAt
                WHERE tag_id = @SourceTagId AND deleted_at IS NULL
                """, new { DeletedAt = deletedAt, SourceTagId = t.Id });
        Assert.That(changedLinks, Is.EqualTo(1));
        Assert.That(await data.UpdateTagInScopeAsync(waiterScope, lockedT, observedVersion), Is.EqualTo(1));
        await waiter.CommitAsync();

        await using var sql = await database.OpenConnectionAsync();
        var links = await data.ReadFileTagsAsync(sql, file.Id);
        var liveLinks = links.Where(link => link.DeletedAt is null).ToArray();
        var fileState = await data.ReadFileVersionAsync(sql, file.Id);
        var tRow = await data.ReadTagAsync(sql, t.Id);
        var uRow = await data.ReadTagAsync(sql, u.Id);
        Assert.Multiple(() =>
        {
            Assert.That(fileState.Version, Is.EqualTo(6));
            Assert.That(fileState.UpdatedAt, Is.EqualTo(markTime));
            Assert.That(tRow.Status, Is.EqualTo(FolderRepositoryTestDatabase.ToLabel(TagStatus.Deleted)));
            Assert.That(tRow.Version, Is.EqualTo(2));
            Assert.That(tRow.DeletedAt, Is.EqualTo(deletedAt));
            Assert.That(uRow.Status, Is.EqualTo(FolderRepositoryTestDatabase.ToLabel(TagStatus.Active)));
            Assert.That(uRow.Version, Is.EqualTo(1));
            Assert.That(links, Has.Count.EqualTo(1));
            Assert.That(links[0].Id, Is.EqualTo(originalLinkId));
            Assert.That(links[0].CreatedByUserId, Is.EqualTo(FolderRepositoryTestDatabase.UserId));
            Assert.That(links[0].CreatedAt, Is.EqualTo(markTime));
        });
        if (merge)
        {
            Assert.Multiple(() =>
            {
                Assert.That(liveLinks, Has.Length.EqualTo(1));
                Assert.That(liveLinks[0].TagId, Is.EqualTo(u.Id));
                Assert.That(liveLinks[0].DeletedAt, Is.Null);
                Assert.That(links.Any(link => link.TagId == t.Id && link.DeletedAt is null), Is.False);
            });
        }
        else
        {
            Assert.Multiple(() =>
            {
                Assert.That(liveLinks, Is.Empty);
                Assert.That(links[0].TagId, Is.EqualTo(t.Id));
                Assert.That(links[0].DeletedAt, Is.EqualTo(deletedAt));
                Assert.That(links.Any(link => link.TagId == t.Id && link.DeletedAt is null), Is.False);
            });
        }
    }
}
