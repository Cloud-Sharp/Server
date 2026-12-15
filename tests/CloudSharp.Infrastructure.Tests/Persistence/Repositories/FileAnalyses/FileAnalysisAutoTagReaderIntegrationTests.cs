using CloudSharp.Core.Domain.Tags;
using CloudSharp.Infrastructure.Tests.Persistence.Repositories.Tags;
using Dapper;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.FileAnalyses;

/// <summary>RP-57 IFileAnalysisAutoTagReader의 PostgreSQL 계약이다.</summary>
[TestFixture]
[Explicit]
[Category("Integration")]
[Category("TagRepositoryContract")]
[NonParallelizable]
public sealed class FileAnalysisAutoTagReaderIntegrationTests
{
    private FolderRepositoryTestDatabase? database;
    private TagRepositoryTestData? data;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        TagRepositoryContractGate.EnsureEnabled();
        database = new FolderRepositoryTestDatabase("cloudsharp_auto_tag_reader_tests");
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
    public async Task FindByKeyForShareAsync_RP_57_DB_01_WithoutActiveTransaction_ShouldPropagateInvalidOperationException()
    {
        await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            "Image",
            createdByUserId: null,
            autoTagKey: TagRepositoryTestData.ImageKey);
        await using var scope = database!.CreateScope();
        Assert.That(scope.Context.Database.CurrentTransaction, Is.Null);

        Assert.ThrowsAsync<InvalidOperationException>(
            () => scope.AutoTagReader.FindByKeyForShareAsync(
                FolderRepositoryTestDatabase.SpaceId, TagRepositoryTestData.ImageKey));
    }

    [Test]
    public async Task FindByKeyForShareAsync_RP_57_DB_02_WithKeyedTags_ShouldReturnIndependentSnapshotsRegardlessOfStatus()
    {
        var imageTag = await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            "Photos",
            color: "#111111",
            createdByUserId: null,
            autoTagKey: TagRepositoryTestData.ImageKey,
            version: 3,
            createdAt: FolderRepositoryTestDatabase.CreatedAt,
            updatedAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(5));
        await data!.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "image");
        var deletedCreatedAt = FolderRepositoryTestDatabase.CreatedAt.AddMinutes(1);
        var deletedAt = FolderRepositoryTestDatabase.CreatedAt.AddMinutes(30);
        var deletedUpdatedAt = FolderRepositoryTestDatabase.CreatedAt.AddHours(1);
        var codeTag = await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            "Code",
            status: TagStatus.Deleted,
            autoTagKey: TagRepositoryTestData.CodeKey,
            version: 4,
            createdAt: deletedCreatedAt,
            updatedAt: deletedUpdatedAt,
            deletedAt: deletedAt);
        await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.OtherSpaceId,
            "Photos",
            createdByUserId: null,
            autoTagKey: TagRepositoryTestData.ImageKey);
        await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.OtherSpaceId,
            "Code",
            createdByUserId: null,
            autoTagKey: TagRepositoryTestData.CodeKey);
        await using var sql = await database!.OpenConnectionAsync();
        var imageRow = await data.ReadTagAsync(sql, imageTag.Id);
        var codeRow = await data.ReadTagAsync(sql, codeTag.Id);
        await using var scope = database.CreateScope();
        await using var transaction = await scope.Context.Database.BeginTransactionAsync();

        var first = FolderRepositoryAssertions.RequireSuccess(
            await scope.AutoTagReader.FindByKeyForShareAsync(
                FolderRepositoryTestDatabase.SpaceId, TagRepositoryTestData.ImageKey));
        Assert.That(first, Is.Not.Null);
        var mutatedAt = FolderRepositoryTestDatabase.CreatedAt.AddHours(2);
        FolderRepositoryAssertions.AssertSuccess(first!.Rename("Memory name", mutatedAt));
        var second = FolderRepositoryAssertions.RequireSuccess(
            await scope.AutoTagReader.FindByKeyForShareAsync(
                FolderRepositoryTestDatabase.SpaceId, TagRepositoryTestData.ImageKey));
        var deleted = FolderRepositoryAssertions.RequireSuccess(
            await scope.AutoTagReader.FindByKeyForShareAsync(
                FolderRepositoryTestDatabase.SpaceId, TagRepositoryTestData.CodeKey));

        Assert.Multiple(() =>
        {
            Assert.That(second, Is.Not.Null);
            Assert.That(second!.Id, Is.EqualTo(imageTag.Id));
            Assert.That(second.Name, Is.EqualTo("Photos"));
            Assert.That(second.Version, Is.EqualTo(3));
            Assert.That(second, Is.Not.SameAs(first));
            Assert.That(first.Name, Is.EqualTo("Memory name"));
            Assert.That(deleted, Is.Not.Null);
            Assert.That(deleted!.Id, Is.EqualTo(codeTag.Id));
            Assert.That(deleted.Status, Is.EqualTo(TagStatus.Deleted));
            Assert.That(scope.Context.ChangeTracker.Entries(), Is.Empty);
        });
        TagRepositoryTestData.AssertTagMatchesRow(second!, imageRow);
        TagRepositoryTestData.AssertTagMatchesRow(deleted!, codeRow);
        await transaction.RollbackAsync();
        Assert.That((await data.ReadTagAsync(sql, imageTag.Id)).Name, Is.EqualTo("Photos"));
    }

    [Test]
    public async Task FindByKeyForShareAsync_RP_57_DB_03_WithNoKeyInSpace_ShouldReturnSuccessNull()
    {
        await data!.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "image");
        await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.OtherSpaceId,
            "image",
            createdByUserId: null,
            autoTagKey: TagRepositoryTestData.ImageKey);
        await using var scope = database!.CreateScope();
        await using var transaction = await scope.Context.Database.BeginTransactionAsync();

        var missingImageKey = await scope.AutoTagReader.FindByKeyForShareAsync(
            FolderRepositoryTestDatabase.SpaceId, TagRepositoryTestData.ImageKey);
        var missingCodeKey = await scope.AutoTagReader.FindByKeyForShareAsync(
            FolderRepositoryTestDatabase.SpaceId, TagRepositoryTestData.CodeKey);

        Assert.Multiple(() =>
        {
            FolderRepositoryAssertions.AssertSuccess(missingImageKey);
            Assert.That(missingImageKey.Value, Is.Null);
            FolderRepositoryAssertions.AssertSuccess(missingCodeKey);
            Assert.That(missingCodeKey.Value, Is.Null);
        });
        await transaction.RollbackAsync();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task FindByKeyForShareAsync_RP_57_DB_04_WhileSharedKeyLockHeld_ShouldAllowShareAndBlockUpdate(
        bool deleted)
    {
        var seeded = deleted
            ? await data!.InsertTagAsync(
                FolderRepositoryTestDatabase.SpaceId,
                "Image",
                status: TagStatus.Deleted,
                createdByUserId: null,
                autoTagKey: TagRepositoryTestData.ImageKey,
                version: 2,
                createdAt: FolderRepositoryTestDatabase.CreatedAt,
                updatedAt: FolderRepositoryTestDatabase.CreatedAt.AddHours(1),
                deletedAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(30))
            : await data!.InsertTagAsync(
                FolderRepositoryTestDatabase.SpaceId,
                "Image",
                createdByUserId: null,
                autoTagKey: TagRepositoryTestData.ImageKey);
        await using var holderScope = database!.CreateScope();
        await using var holderTransaction = await holderScope.Context.Database.BeginTransactionAsync();
        var holderPid = await holderScope.GetBackendPidAsync();
        var held = FolderRepositoryAssertions.RequireSuccess(
            await holderScope.AutoTagReader.FindByKeyForShareAsync(
                FolderRepositoryTestDatabase.SpaceId, TagRepositoryTestData.ImageKey));
        Assert.Multiple(() =>
        {
            Assert.That(held, Is.Not.Null);
            Assert.That(held!.Id, Is.EqualTo(seeded.Id));
            Assert.That(held.Status, Is.EqualTo(deleted ? TagStatus.Deleted : TagStatus.Active));
        });

        await using var sharedScope = database.CreateScope();
        await using var sharedTransaction = await sharedScope.Context.Database.BeginTransactionAsync();
        var shared = FolderRepositoryAssertions.RequireSuccess(
            await sharedScope.AutoTagReader.FindByKeyForShareAsync(
                FolderRepositoryTestDatabase.SpaceId, TagRepositoryTestData.ImageKey)
                .WaitAsync(FolderRepositoryTestDatabase.Timeout));
        Assert.That(shared?.Id, Is.EqualTo(seeded.Id));
        await sharedTransaction.CommitAsync();

        await using var waiterScope = database.CreateScope();
        await using var waiter = await TagRepositoryLocking.StartWaiterAsync(
            waiterScope,
            ct => waiterScope.Tags.ReadForUpdateAsync(
                FolderRepositoryTestDatabase.SpaceId, [seeded.PublicId], ct));
        await using var observer = await database.OpenConnectionAsync();
        await TagRepositoryLocking.WaitUntilBlockedByAsync(observer, waiter, holderPid);
        Assert.That(waiter.Call.IsCompleted, Is.False);

        await holderTransaction.CommitAsync();

        var locked = FolderRepositoryAssertions.RequireSuccess(
            await waiter.Call.WaitAsync(FolderRepositoryTestDatabase.Timeout));
        Assert.Multiple(() =>
        {
            Assert.That(locked, Has.Count.EqualTo(1));
            Assert.That(locked[0].Id, Is.EqualTo(seeded.Id));
            Assert.That(locked[0].Status, Is.EqualTo(deleted ? TagStatus.Deleted : TagStatus.Active));
        });
        await waiter.CommitAsync();
    }

    [Test]
    public async Task FindByKeyForShareAsync_RP_57_DB_05_AfterConcurrentDeleteCommit_ShouldReturnDeletedTag()
    {
        var seeded = await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            "Image",
            createdByUserId: null,
            autoTagKey: TagRepositoryTestData.ImageKey,
            version: 5,
            createdAt: FolderRepositoryTestDatabase.CreatedAt,
            updatedAt: FolderRepositoryTestDatabase.CreatedAt);
        var deletedAt = FolderRepositoryTestDatabase.CreatedAt.AddHours(1);
        await using var holderScope = database!.CreateScope();
        await using var holderTransaction = await holderScope.Context.Database.BeginTransactionAsync();
        var holderPid = await holderScope.GetBackendPidAsync();
        var locked = FolderRepositoryAssertions.RequireSuccess(
            await holderScope.Tags.ReadForUpdateAsync(
                FolderRepositoryTestDatabase.SpaceId, [seeded.PublicId])).Single();

        await using var waiterScope = database.CreateScope();
        await using var waiter = await TagRepositoryLocking.StartWaiterAsync(
            waiterScope,
            ct => waiterScope.AutoTagReader.FindByKeyForShareAsync(
                FolderRepositoryTestDatabase.SpaceId, TagRepositoryTestData.ImageKey, ct));
        await using var observer = await database.OpenConnectionAsync();
        await TagRepositoryLocking.WaitUntilBlockedByAsync(observer, waiter, holderPid);

        FolderRepositoryAssertions.AssertSuccess(locked.Delete(deletedAt));
        FolderRepositoryAssertions.AssertSuccess(
            await holderScope.TagWriter.UpdateAsync(locked, expectedVersion: 5));
        FolderRepositoryAssertions.AssertSuccess(await holderScope.UnitOfWork.SaveChangesAsync());
        await holderTransaction.CommitAsync();

        var returned = FolderRepositoryAssertions.RequireSuccess(
            await waiter.Call.WaitAsync(FolderRepositoryTestDatabase.Timeout));
        await waiter.CommitAsync();

        await using var sql = await database.OpenConnectionAsync();
        var row = await data.ReadTagAsync(sql, seeded.Id);
        Assert.That(returned, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(returned!.Status, Is.EqualTo(TagStatus.Deleted));
            Assert.That(returned.AutoTagKey, Is.EqualTo(TagRepositoryTestData.ImageKey));
            Assert.That(returned.Version, Is.EqualTo(6));
            Assert.That(returned.DeletedAt, Is.EqualTo(deletedAt));
            Assert.That(row.Status, Is.EqualTo(FolderRepositoryTestDatabase.ToLabel(TagStatus.Deleted)));
            Assert.That(row.Version, Is.EqualTo(6));
            Assert.That(row.AutoTagKey, Is.EqualTo(TagRepositoryTestData.ImageKey));
            Assert.That(row.DeletedAt, Is.EqualTo(deletedAt));
        });
        TagRepositoryTestData.AssertTagMatchesRow(returned, row);
    }

    [Test]
    public async Task FindByKeyForShareAsync_RP_57_DB_05_ReaderOnlyCompanion_ShouldReturnDeletedTagAfterCommit()
    {
        var seeded = await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            "Image",
            createdByUserId: null,
            autoTagKey: TagRepositoryTestData.ImageKey,
            version: 5,
            createdAt: FolderRepositoryTestDatabase.CreatedAt,
            updatedAt: FolderRepositoryTestDatabase.CreatedAt);
        var deletedAt = FolderRepositoryTestDatabase.CreatedAt.AddHours(1);
        await using var holderScope = database!.CreateScope();
        await using var holderTransaction = await holderScope.Context.Database.BeginTransactionAsync();
        var holderPid = await holderScope.GetBackendPidAsync();
        var locked = FolderRepositoryAssertions.RequireSuccess(
            await holderScope.Tags.ReadForUpdateAsync(
                FolderRepositoryTestDatabase.SpaceId, [seeded.PublicId])).Single();

        await using var waiterScope = database.CreateScope();
        await using var waiter = await TagRepositoryLocking.StartWaiterAsync(
            waiterScope,
            ct => waiterScope.AutoTagReader.FindByKeyForShareAsync(
                FolderRepositoryTestDatabase.SpaceId, TagRepositoryTestData.ImageKey, ct));
        await using var observer = await database.OpenConnectionAsync();
        await TagRepositoryLocking.WaitUntilBlockedByAsync(observer, waiter, holderPid);

        FolderRepositoryAssertions.AssertSuccess(locked.Delete(deletedAt));
        Assert.That(await data.UpdateTagInScopeAsync(holderScope, locked, expectedVersion: 5), Is.EqualTo(1));
        await holderTransaction.CommitAsync();

        var returned = FolderRepositoryAssertions.RequireSuccess(
            await waiter.Call.WaitAsync(FolderRepositoryTestDatabase.Timeout));
        await waiter.CommitAsync();

        await using var sql = await database.OpenConnectionAsync();
        var row = await data.ReadTagAsync(sql, seeded.Id);
        Assert.That(returned, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(returned!.Status, Is.EqualTo(TagStatus.Deleted));
            Assert.That(returned.AutoTagKey, Is.EqualTo(TagRepositoryTestData.ImageKey));
            Assert.That(returned.Version, Is.EqualTo(6));
            Assert.That(returned.DeletedAt, Is.EqualTo(deletedAt));
            Assert.That(row.Status, Is.EqualTo(FolderRepositoryTestDatabase.ToLabel(TagStatus.Deleted)));
            Assert.That(row.Version, Is.EqualTo(6));
            Assert.That(row.AutoTagKey, Is.EqualTo(TagRepositoryTestData.ImageKey));
            Assert.That(row.DeletedAt, Is.EqualTo(deletedAt));
        });
        TagRepositoryTestData.AssertTagMatchesRow(returned, row);
    }

    [Test]
    public async Task FindActiveByNameForUpdateAsync_RP_57_DB_06_WithoutActiveTransaction_ShouldPropagateInvalidOperationException()
    {
        await data!.InsertTagAsync(FolderRepositoryTestDatabase.SpaceId, "Image");
        await using var scope = database!.CreateScope();
        Assert.That(scope.Context.Database.CurrentTransaction, Is.Null);

        Assert.ThrowsAsync<InvalidOperationException>(
            () => scope.AutoTagReader.FindActiveByNameForUpdateAsync(
                FolderRepositoryTestDatabase.SpaceId, "IMAGE"));
    }

    [TestCase(null)]
    [TestCase(TagRepositoryTestData.CodeKey)]
    public async Task FindActiveByNameForUpdateAsync_RP_57_DB_07_ShouldReturnActiveTagIndependentSnapshotAndLockOnlyIt(
        string? autoTagKey)
    {
        var deleted = await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            "Image",
            status: TagStatus.Deleted,
            createdAt: FolderRepositoryTestDatabase.CreatedAt,
            updatedAt: FolderRepositoryTestDatabase.CreatedAt.AddHours(1),
            deletedAt: FolderRepositoryTestDatabase.CreatedAt.AddMinutes(30));
        var active = await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            "Image",
            color: "#111111",
            createdByUserId: autoTagKey is null ? FolderRepositoryTestDatabase.UserId : null,
            autoTagKey: autoTagKey,
            version: 5,
            createdAt: FolderRepositoryTestDatabase.CreatedAt,
            updatedAt: FolderRepositoryTestDatabase.CreatedAt);
        var foreign = await data!.InsertTagAsync(FolderRepositoryTestDatabase.OtherSpaceId, "Image");
        await using var sql = await database!.OpenConnectionAsync();
        var activeRow = await data.ReadTagAsync(sql, active.Id);
        await using var scope = database.CreateScope();
        await using var transaction = await scope.Context.Database.BeginTransactionAsync();

        var first = FolderRepositoryAssertions.RequireSuccess(
            await scope.AutoTagReader.FindActiveByNameForUpdateAsync(
                FolderRepositoryTestDatabase.SpaceId, "IMAGE"));
        Assert.That(first, Is.Not.Null);
        Assert.That(first!.Id, Is.EqualTo(active.Id));
        Assert.That(first.AutoTagKey, Is.EqualTo(autoTagKey));
        FolderRepositoryAssertions.AssertSuccess(first.ChangeColor("#222222", FolderRepositoryTestDatabase.CreatedAt.AddHours(2)));
        var second = FolderRepositoryAssertions.RequireSuccess(
            await scope.AutoTagReader.FindActiveByNameForUpdateAsync(
                FolderRepositoryTestDatabase.SpaceId, "IMAGE"));

        Assert.Multiple(() =>
        {
            Assert.That(second, Is.Not.Null);
            Assert.That(second!.Id, Is.EqualTo(active.Id));
            Assert.That(second.Color, Is.EqualTo("#111111"));
            Assert.That(second.AutoTagKey, Is.EqualTo(autoTagKey));
            Assert.That(second, Is.Not.SameAs(first));
            Assert.That(first.Color, Is.EqualTo("#222222"));
        });
        TagRepositoryTestData.AssertTagMatchesRow(second!, activeRow);

        await using (var competitor = await database.OpenConnectionAsync())
        await using (var competitorTransaction = await competitor.BeginTransactionAsync())
        {
            var deletedLock = await TagRepositoryLocking.TryLockAsync(
                competitor, deleted.Id, TagLockProbe.Update, competitorTransaction);
            var foreignLock = await TagRepositoryLocking.TryLockAsync(
                competitor, foreign.Id, TagLockProbe.Update, competitorTransaction);
            Assert.Multiple(() =>
            {
                Assert.That(deletedLock, Is.Null);
                Assert.That(foreignLock, Is.Null);
            });
            await competitorTransaction.CommitAsync();
        }

        await transaction.RollbackAsync();
    }

    [Test]
    public async Task FindActiveByNameForUpdateAsync_RP_57_DB_08_WithOnlyDeletedOrForeignName_ShouldReturnSuccessNull()
    {
        await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId, "Image", status: TagStatus.Deleted);
        await data!.InsertTagAsync(FolderRepositoryTestDatabase.OtherSpaceId, "Image");
        await using var scope = database!.CreateScope();
        await using var transaction = await scope.Context.Database.BeginTransactionAsync();

        var deletedOnly = await scope.AutoTagReader.FindActiveByNameForUpdateAsync(
            FolderRepositoryTestDatabase.SpaceId, "IMAGE");
        var missing = await scope.AutoTagReader.FindActiveByNameForUpdateAsync(
            FolderRepositoryTestDatabase.SpaceId, "CODE");

        Assert.Multiple(() =>
        {
            FolderRepositoryAssertions.AssertSuccess(deletedOnly);
            Assert.That(deletedOnly.Value, Is.Null);
            FolderRepositoryAssertions.AssertSuccess(missing);
            Assert.That(missing.Value, Is.Null);
        });
        await transaction.RollbackAsync();
    }

    [Test]
    public async Task FindActiveByNameForUpdateAsync_RP_57_DB_09_WhileUpdateLockHeld_ShouldAllowKeyShareAndRejectShare()
    {
        var seeded = await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            "Image",
            color: "#111111",
            version: 5,
            createdAt: FolderRepositoryTestDatabase.CreatedAt,
            updatedAt: FolderRepositoryTestDatabase.CreatedAt);
        await using var holderScope = database!.CreateScope();
        await using var holderTransaction = await holderScope.Context.Database.BeginTransactionAsync();
        var holderPid = await holderScope.GetBackendPidAsync();
        var locked = FolderRepositoryAssertions.RequireSuccess(
            await holderScope.AutoTagReader.FindActiveByNameForUpdateAsync(
                FolderRepositoryTestDatabase.SpaceId, "IMAGE"));
        Assert.Multiple(() =>
        {
            Assert.That(locked, Is.Not.Null);
            Assert.That(locked!.Id, Is.EqualTo(seeded.Id));
            Assert.That(locked.Version, Is.EqualTo(5));
            Assert.That(locked.AutoTagKey, Is.Null);
        });

        await using (var keyShare = await database.OpenConnectionAsync())
        await using (var keyShareTransaction = await keyShare.BeginTransactionAsync())
        {
            var acquired = await TagRepositoryLocking.TryLockAsync(
                keyShare, seeded.Id, TagLockProbe.KeyShare, keyShareTransaction)
                .WaitAsync(FolderRepositoryTestDatabase.Timeout);
            Assert.That(acquired, Is.Null);
            await keyShareTransaction.CommitAsync();
        }

        await using (var share = await database.OpenConnectionAsync())
        await using (var shareTransaction = await share.BeginTransactionAsync())
        {
            var unavailable = await TagRepositoryLocking.TryLockAsync(
                share, seeded.Id, TagLockProbe.Share, shareTransaction)
                .WaitAsync(FolderRepositoryTestDatabase.Timeout);
            Assert.That(unavailable, Is.EqualTo(TagRepositoryLocking.LockNotAvailable));
            await shareTransaction.RollbackAsync();
        }

        await using var waiterScope = database.CreateScope();
        await using var waiter = await TagRepositoryLocking.StartWaiterAsync(
            waiterScope,
            ct => waiterScope.Tags.ReadForUpdateAsync(
                FolderRepositoryTestDatabase.SpaceId, [seeded.PublicId], ct));
        await using var observer = await database.OpenConnectionAsync();
        await TagRepositoryLocking.WaitUntilBlockedByAsync(observer, waiter, holderPid);

        FolderRepositoryAssertions.AssertSuccess(locked!.AssignAutoTagKey(TagRepositoryTestData.ImageKey));
        FolderRepositoryAssertions.AssertSuccess(
            await holderScope.TagWriter.UpdateAsync(locked, expectedVersion: 5));
        FolderRepositoryAssertions.AssertSuccess(await holderScope.UnitOfWork.SaveChangesAsync());
        await holderTransaction.CommitAsync();

        var returned = FolderRepositoryAssertions.RequireSuccess(
            await waiter.Call.WaitAsync(FolderRepositoryTestDatabase.Timeout)).Single();
        Assert.Multiple(() =>
        {
            Assert.That(returned.AutoTagKey, Is.EqualTo(TagRepositoryTestData.ImageKey));
            Assert.That(returned.Version, Is.EqualTo(5));
            Assert.That(returned.UpdatedAt, Is.EqualTo(FolderRepositoryTestDatabase.CreatedAt));
            Assert.That(returned.Name, Is.EqualTo("Image"));
        });
        var observedVersion = returned.Version;
        var renamedAt = FolderRepositoryTestDatabase.CreatedAt.AddHours(1);
        FolderRepositoryAssertions.AssertSuccess(returned.UpdateNameAndColor("Photos", null, renamedAt));
        FolderRepositoryAssertions.AssertSuccess(
            await waiterScope.TagWriter.UpdateAsync(returned, expectedVersion: observedVersion));
        FolderRepositoryAssertions.AssertSuccess(await waiterScope.UnitOfWork.SaveChangesAsync());
        await waiter.CommitAsync();

        await using var sql = await database.OpenConnectionAsync();
        var stored = await data.ReadTagAsync(sql, seeded.Id);
        Assert.Multiple(() =>
        {
            Assert.That(stored.Name, Is.EqualTo("Photos"));
            Assert.That(stored.NormalizedName, Is.EqualTo("PHOTOS"));
            Assert.That(stored.Version, Is.EqualTo(6));
            Assert.That(stored.AutoTagKey, Is.EqualTo(TagRepositoryTestData.ImageKey));
            Assert.That(stored.UpdatedAt, Is.EqualTo(renamedAt));
            Assert.That(stored.DeletedAt, Is.Null);
        });
    }

    [Test]
    public async Task FindActiveByNameForUpdateAsync_RP_57_DB_09_ReaderOnlyCompanion_ShouldPreserveLockCompatibilityAndCommittedKey()
    {
        var seeded = await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            "Image",
            color: "#111111",
            version: 5,
            createdAt: FolderRepositoryTestDatabase.CreatedAt,
            updatedAt: FolderRepositoryTestDatabase.CreatedAt);
        await using var holderScope = database!.CreateScope();
        await using var holderTransaction = await holderScope.Context.Database.BeginTransactionAsync();
        var holderPid = await holderScope.GetBackendPidAsync();
        var locked = FolderRepositoryAssertions.RequireSuccess(
            await holderScope.AutoTagReader.FindActiveByNameForUpdateAsync(
                FolderRepositoryTestDatabase.SpaceId, "IMAGE"));
        Assert.Multiple(() =>
        {
            Assert.That(locked, Is.Not.Null);
            Assert.That(locked!.Id, Is.EqualTo(seeded.Id));
            Assert.That(locked.Version, Is.EqualTo(5));
            Assert.That(locked.AutoTagKey, Is.Null);
        });

        await using (var keyShare = await database.OpenConnectionAsync())
        await using (var keyShareTransaction = await keyShare.BeginTransactionAsync())
        {
            var acquired = await TagRepositoryLocking.TryLockAsync(
                keyShare, seeded.Id, TagLockProbe.KeyShare, keyShareTransaction)
                .WaitAsync(FolderRepositoryTestDatabase.Timeout);
            Assert.That(acquired, Is.Null);
            await keyShareTransaction.CommitAsync();
        }

        await using (var share = await database.OpenConnectionAsync())
        await using (var shareTransaction = await share.BeginTransactionAsync())
        {
            var unavailable = await TagRepositoryLocking.TryLockAsync(
                share, seeded.Id, TagLockProbe.Share, shareTransaction)
                .WaitAsync(FolderRepositoryTestDatabase.Timeout);
            Assert.That(unavailable, Is.EqualTo(TagRepositoryLocking.LockNotAvailable));
            await shareTransaction.RollbackAsync();
        }

        await using var waiterScope = database.CreateScope();
        await using var waiter = await TagRepositoryLocking.StartWaiterAsync(
            waiterScope,
            ct => waiterScope.Tags.ReadForUpdateAsync(
                FolderRepositoryTestDatabase.SpaceId, [seeded.PublicId], ct));
        await using var observer = await database.OpenConnectionAsync();
        await TagRepositoryLocking.WaitUntilBlockedByAsync(observer, waiter, holderPid);

        FolderRepositoryAssertions.AssertSuccess(locked!.AssignAutoTagKey(TagRepositoryTestData.ImageKey));
        Assert.That(await data.UpdateTagInScopeAsync(holderScope, locked, expectedVersion: 5), Is.EqualTo(1));
        await holderTransaction.CommitAsync();

        var returned = FolderRepositoryAssertions.RequireSuccess(
            await waiter.Call.WaitAsync(FolderRepositoryTestDatabase.Timeout)).Single();
        Assert.Multiple(() =>
        {
            Assert.That(returned.AutoTagKey, Is.EqualTo(TagRepositoryTestData.ImageKey));
            Assert.That(returned.Version, Is.EqualTo(5));
            Assert.That(returned.UpdatedAt, Is.EqualTo(FolderRepositoryTestDatabase.CreatedAt));
            Assert.That(returned.Name, Is.EqualTo("Image"));
        });
        var observedVersion = returned.Version;
        var renamedAt = FolderRepositoryTestDatabase.CreatedAt.AddHours(1);
        FolderRepositoryAssertions.AssertSuccess(returned.UpdateNameAndColor("Photos", null, renamedAt));
        Assert.That(await data.UpdateTagInScopeAsync(waiterScope, returned, observedVersion), Is.EqualTo(1));
        await waiter.CommitAsync();

        await using var sql = await database.OpenConnectionAsync();
        var stored = await data.ReadTagAsync(sql, seeded.Id);
        Assert.Multiple(() =>
        {
            Assert.That(stored.Name, Is.EqualTo("Photos"));
            Assert.That(stored.NormalizedName, Is.EqualTo("PHOTOS"));
            Assert.That(stored.Version, Is.EqualTo(6));
            Assert.That(stored.AutoTagKey, Is.EqualTo(TagRepositoryTestData.ImageKey));
            Assert.That(stored.UpdatedAt, Is.EqualTo(renamedAt));
            Assert.That(stored.DeletedAt, Is.Null);
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task FindActiveByNameForUpdateAsync_RP_57_DB_10_AfterRenameOrDeleteCommit_ShouldRecheckAndReturnNull(
        bool deleteInsteadOfRename)
    {
        var seeded = await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            "Image",
            version: 5,
            createdAt: FolderRepositoryTestDatabase.CreatedAt,
            updatedAt: FolderRepositoryTestDatabase.CreatedAt);
        var changedAt = FolderRepositoryTestDatabase.CreatedAt.AddHours(1);
        await using var holderScope = database!.CreateScope();
        await using var holderTransaction = await holderScope.Context.Database.BeginTransactionAsync();
        var holderPid = await holderScope.GetBackendPidAsync();
        var locked = FolderRepositoryAssertions.RequireSuccess(
            await holderScope.Tags.ReadForUpdateAsync(
                FolderRepositoryTestDatabase.SpaceId, [seeded.PublicId])).Single();

        await using var waiterScope = database.CreateScope();
        await using var waiter = await TagRepositoryLocking.StartWaiterAsync(
            waiterScope,
            ct => waiterScope.AutoTagReader.FindActiveByNameForUpdateAsync(
                FolderRepositoryTestDatabase.SpaceId, "IMAGE", ct));
        await using var observer = await database.OpenConnectionAsync();
        await TagRepositoryLocking.WaitUntilBlockedByAsync(observer, waiter, holderPid);

        FolderRepositoryAssertions.AssertSuccess(
            deleteInsteadOfRename ? locked.Delete(changedAt) : locked.Rename("Photos", changedAt));
        FolderRepositoryAssertions.AssertSuccess(
            await holderScope.TagWriter.UpdateAsync(locked, expectedVersion: 5));
        FolderRepositoryAssertions.AssertSuccess(await holderScope.UnitOfWork.SaveChangesAsync());
        await holderTransaction.CommitAsync();

        var found = FolderRepositoryAssertions.RequireSuccess(
            await waiter.Call.WaitAsync(FolderRepositoryTestDatabase.Timeout));
        await waiter.CommitAsync();

        Assert.That(found, Is.Null);
        await using var sql = await database.OpenConnectionAsync();
        var activeWithImageName = await sql.QuerySingleAsync<long>("""
            SELECT COUNT(*) FROM tags
            WHERE space_id = @SpaceId AND normalized_name = 'IMAGE'
              AND status = 'ACTIVE'::tag_status_t
            """, new { SpaceId = FolderRepositoryTestDatabase.SpaceId });
        var stored = await data.ReadTagAsync(sql, seeded.Id);
        Assert.Multiple(() =>
        {
            Assert.That(activeWithImageName, Is.Zero);
            Assert.That(stored.Version, Is.EqualTo(6));
        });
        if (deleteInsteadOfRename)
        {
            Assert.Multiple(() =>
            {
                Assert.That(stored.Status, Is.EqualTo(FolderRepositoryTestDatabase.ToLabel(TagStatus.Deleted)));
                Assert.That(stored.DeletedAt, Is.EqualTo(changedAt));
            });
        }
        else
        {
            Assert.Multiple(() =>
            {
                Assert.That(stored.Status, Is.EqualTo(FolderRepositoryTestDatabase.ToLabel(TagStatus.Active)));
                Assert.That(stored.Name, Is.EqualTo("Photos"));
                Assert.That(stored.NormalizedName, Is.EqualTo("PHOTOS"));
            });
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task FindActiveByNameForUpdateAsync_RP_57_DB_10_ReaderOnlyCompanion_ShouldRecheckAndReturnNull(
        bool deleteInsteadOfRename)
    {
        var seeded = await data!.InsertTagAsync(
            FolderRepositoryTestDatabase.SpaceId,
            "Image",
            version: 5,
            createdAt: FolderRepositoryTestDatabase.CreatedAt,
            updatedAt: FolderRepositoryTestDatabase.CreatedAt);
        var changedAt = FolderRepositoryTestDatabase.CreatedAt.AddHours(1);
        await using var holderScope = database!.CreateScope();
        await using var holderTransaction = await holderScope.Context.Database.BeginTransactionAsync();
        var holderPid = await holderScope.GetBackendPidAsync();
        var locked = FolderRepositoryAssertions.RequireSuccess(
            await holderScope.Tags.ReadForUpdateAsync(
                FolderRepositoryTestDatabase.SpaceId, [seeded.PublicId])).Single();

        await using var waiterScope = database.CreateScope();
        await using var waiter = await TagRepositoryLocking.StartWaiterAsync(
            waiterScope,
            ct => waiterScope.AutoTagReader.FindActiveByNameForUpdateAsync(
                FolderRepositoryTestDatabase.SpaceId, "IMAGE", ct));
        await using var observer = await database.OpenConnectionAsync();
        await TagRepositoryLocking.WaitUntilBlockedByAsync(observer, waiter, holderPid);

        FolderRepositoryAssertions.AssertSuccess(
            deleteInsteadOfRename ? locked.Delete(changedAt) : locked.Rename("Photos", changedAt));
        Assert.That(await data.UpdateTagInScopeAsync(holderScope, locked, expectedVersion: 5), Is.EqualTo(1));
        await holderTransaction.CommitAsync();

        var found = FolderRepositoryAssertions.RequireSuccess(
            await waiter.Call.WaitAsync(FolderRepositoryTestDatabase.Timeout));
        await waiter.CommitAsync();

        Assert.That(found, Is.Null);
        await using var sql = await database.OpenConnectionAsync();
        var activeWithImageName = await sql.QuerySingleAsync<long>("""
            SELECT COUNT(*) FROM tags
            WHERE space_id = @SpaceId AND normalized_name = @NormalizedName
              AND status = @Status::tag_status_t
            """, new
        {
            SpaceId = FolderRepositoryTestDatabase.SpaceId,
            NormalizedName = "IMAGE",
            Status = FolderRepositoryTestDatabase.ToLabel(TagStatus.Active),
        });
        var stored = await data.ReadTagAsync(sql, seeded.Id);
        Assert.Multiple(() =>
        {
            Assert.That(activeWithImageName, Is.Zero);
            Assert.That(stored.Version, Is.EqualTo(6));
        });
        if (deleteInsteadOfRename)
        {
            Assert.Multiple(() =>
            {
                Assert.That(stored.Status, Is.EqualTo(FolderRepositoryTestDatabase.ToLabel(TagStatus.Deleted)));
                Assert.That(stored.DeletedAt, Is.EqualTo(changedAt));
            });
        }
        else
        {
            Assert.Multiple(() =>
            {
                Assert.That(stored.Status, Is.EqualTo(FolderRepositoryTestDatabase.ToLabel(TagStatus.Active)));
                Assert.That(stored.Name, Is.EqualTo("Photos"));
                Assert.That(stored.NormalizedName, Is.EqualTo("PHOTOS"));
            });
        }
    }
}
