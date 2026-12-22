using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.ShareLinks;
using CloudSharp.Infrastructure.Tests.Persistence.Repositories.Files;
using Dapper;
using FluentResults;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.ShareLinks;

/// <summary>RP-93·94 IShareLinkCleaner의 PostgreSQL 계약이다.</summary>
[TestFixture]
[Category("Integration")]
[Category("ShareLinkRepositoryContract")]
[NonParallelizable]
public sealed class ShareLinkCleanerIntegrationTests
{
    private readonly FolderRepositoryTestDatabase database = new("cloudsharp_share_link_cleaner");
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
    [Property("CaseId", "RP-93-DB-01")]
    public async Task DeleteEndedAsync_ShouldDeleteInclusiveRevokedAndExpiredRowsOnlyOnce()
    {
        var t = ShareLinkRepositoryTestData.T;
        var created = t.AddHours(-2);
        var updated = t.AddDays(1);
        var target = await database.InsertFileAsync(database.MountId, null, "ended-target.txt");

        var revokedBefore = await data.InsertShareLinkAsync(
            target, ShareLinkStatus.Revoked,
            createdAt: created, updatedAt: updated,
            revokedAt: ShareLinkRepositoryTestData.AddMicroseconds(t, -1));
        var revokedAt = await data.InsertShareLinkAsync(
            target, ShareLinkStatus.Revoked,
            createdAt: created, updatedAt: updated, revokedAt: t);
        var revokedAfter = await data.InsertShareLinkAsync(
            target, ShareLinkStatus.Revoked,
            createdAt: created, updatedAt: updated,
            revokedAt: ShareLinkRepositoryTestData.AddMicroseconds(t, 1));
        var expiredBefore = await data.InsertShareLinkAsync(
            target, ShareLinkStatus.Expired,
            createdAt: created, updatedAt: updated,
            expiresAt: ShareLinkRepositoryTestData.AddMicroseconds(t, -1));
        var expiredAt = await data.InsertShareLinkAsync(
            target, ShareLinkStatus.Expired,
            createdAt: created, updatedAt: updated, expiresAt: t);
        var expiredAfter = await data.InsertShareLinkAsync(
            target, ShareLinkStatus.Expired,
            createdAt: created, updatedAt: updated,
            expiresAt: ShareLinkRepositoryTestData.AddMicroseconds(t, 1));
        var revokedWithFutureExpiry = await data.InsertShareLinkAsync(
            target, ShareLinkStatus.Revoked,
            createdAt: created, updatedAt: t, revokedAt: t.AddHours(-1), expiresAt: t.AddDays(1));
        var activeExpired = await data.InsertShareLinkAsync(
            target, ShareLinkStatus.Active,
            createdAt: created, updatedAt: t.AddHours(-1), expiresAt: t.AddHours(-1));
        var disabledExpired = await data.InsertShareLinkAsync(
            target, ShareLinkStatus.Disabled,
            createdAt: created, updatedAt: t.AddHours(-1), disabledAt: t.AddHours(-1),
            expiresAt: t.AddHours(-1));

        var keptIds = new[]
        {
            revokedAfter.Id, expiredAfter.Id, activeExpired.Id, disabledExpired.Id,
        };
        var deletedIds = new[]
        {
            revokedBefore.Id, revokedAt.Id, revokedWithFutureExpiry.Id, expiredBefore.Id, expiredAt.Id,
        };
        await using var sql = await database.OpenConnectionAsync();
        var before = (await data.ReadShareLinksAsync(sql)).ToDictionary(row => row.Id);
        var targetEntryBefore = await FolderRepositoryAssertions.ReadEntryAsync(sql, target.Id);

        await using (var scope = database.CreateScope())
        {
            var first = await scope.Executor.ExecuteAsync(
                ct => scope.ShareLinkCleaner.DeleteEndedAsync(t, 100, ct));
            var firstCount = ShareLinkRepositoryAssertions.RequireSuccess(first);
            Assert.That(firstCount, Is.EqualTo(5));
        }

        var remaining = await data.ReadShareLinksAsync(sql);
        var expectedRemaining = keptIds.OrderBy(id => id).ToArray();
        Assert.That(remaining.Select(row => row.Id).OrderBy(id => id), Is.EqualTo(expectedRemaining));
        foreach (var deletedId in deletedIds)
        {
            Assert.That(remaining.Select(row => row.Id), Has.No.Member(deletedId));
        }
        foreach (var row in remaining)
        {
            Assert.That(row, Is.EqualTo(before[row.Id]));
        }
        Assert.That(await FolderRepositoryAssertions.ReadEntryAsync(sql, target.Id),
            Is.EqualTo(targetEntryBefore));
        Assert.That(await data.CountRowsAsync(sql, "outbox_events"), Is.Zero);

        await using (var scope = database.CreateScope())
        {
            var repeat = await scope.Executor.ExecuteAsync(
                ct => scope.ShareLinkCleaner.DeleteEndedAsync(t, 100, ct));
            Assert.That(ShareLinkRepositoryAssertions.RequireSuccess(repeat), Is.Zero);
        }
        Assert.That((await data.ReadShareLinksAsync(sql)).Select(row => row.Id).OrderBy(id => id),
            Is.EqualTo(expectedRemaining));
        Assert.That(await data.CountRowsAsync(sql, "outbox_events"), Is.Zero);
    }

    [Test]
    [Property("CaseId", "RP-93-DB-02")]
    public async Task DeleteEndedAsync_ShouldDeleteDeterministicBatchesOrderedByStatusTimeAndId()
    {
        var t = ShareLinkRepositoryTestData.T;
        var created = t.AddDays(-10);
        var updated = t;
        var target = await database.InsertFileAsync(database.MountId, null, "batch-target.txt");
        var r1 = await data.InsertShareLinkAsync(
            target, ShareLinkStatus.Revoked, createdAt: created, updatedAt: updated,
            revokedAt: t.AddDays(-5), id: 2);
        var e1 = await data.InsertShareLinkAsync(
            target, ShareLinkStatus.Expired, createdAt: created, updatedAt: updated,
            expiresAt: t.AddDays(-4), id: 3);
        var r2 = await data.InsertShareLinkAsync(
            target, ShareLinkStatus.Revoked, createdAt: created, updatedAt: updated,
            revokedAt: t.AddDays(-3), id: 4);
        var e2 = await data.InsertShareLinkAsync(
            target, ShareLinkStatus.Expired, createdAt: created, updatedAt: updated,
            expiresAt: t.AddDays(-3), id: 5);
        var r3 = await data.InsertShareLinkAsync(
            target, ShareLinkStatus.Revoked, createdAt: created, updatedAt: updated,
            revokedAt: t.AddDays(-2), id: 1);
        await using var sql = await database.OpenConnectionAsync();
        await using var scope = database.CreateScope();

        var first = await scope.Executor.ExecuteAsync(
            ct => scope.ShareLinkCleaner.DeleteEndedAsync(t, 3, ct));
        Assert.That(ShareLinkRepositoryAssertions.RequireSuccess(first), Is.EqualTo(3));
        var afterFirst = await data.ReadShareLinksAsync(sql);
        Assert.That(afterFirst.Select(row => row.Id).OrderBy(id => id),
            Is.EqualTo(new[] { r3.Id, e2.Id }.OrderBy(id => id)));

        var second = await scope.Executor.ExecuteAsync(
            ct => scope.ShareLinkCleaner.DeleteEndedAsync(t, 3, ct));
        Assert.That(ShareLinkRepositoryAssertions.RequireSuccess(second), Is.EqualTo(2));
        Assert.That(await data.ReadShareLinksAsync(sql), Is.Empty);

        var third = await scope.Executor.ExecuteAsync(
            ct => scope.ShareLinkCleaner.DeleteEndedAsync(t, 3, ct));
        Assert.That(ShareLinkRepositoryAssertions.RequireSuccess(third), Is.Zero);
        Assert.That(await data.CountRowsAsync(sql, "outbox_events"), Is.Zero);
        Assert.That(await FolderRepositoryAssertions.ReadEntryAsync(sql, target.Id), Is.Not.Null);
    }

    [Test]
    [Property("CaseId", "RP-93-DB-03")]
    public async Task DeleteEndedAsync_ShouldRequireTransactionAndRollBack()
    {
        var t = ShareLinkRepositoryTestData.T;
        var target = await database.InsertFileAsync(database.MountId, null, "rollback-target.txt");
        var seeded = await data.InsertShareLinkAsync(
            target, ShareLinkStatus.Revoked,
            createdAt: t.AddDays(-10), updatedAt: t,
            revokedAt: t.AddDays(-1));
        await using var sql = await database.OpenConnectionAsync();
        var before = await data.ReadShareLinkAsync(sql, seeded.Id);
        await using (var scope = database.CreateScope())
        {
            Assert.That(scope.Context.Database.CurrentTransaction, Is.Null);
            Assert.ThrowsAsync<InvalidOperationException>(
                async () => await scope.ShareLinkCleaner.DeleteEndedAsync(t, 10));
        }
        Assert.That(await data.ReadShareLinkAsync(sql, seeded.Id), Is.EqualTo(before));

        await using (var scope = database.CreateScope())
        {
            var rolledBack = await scope.Executor.ExecuteAsync(async ct =>
            {
                var deleted = await scope.ShareLinkCleaner.DeleteEndedAsync(t, 10, ct);
                if (deleted.IsFailed) return Result.Fail(deleted.Errors);
                Assert.That(deleted.Value, Is.EqualTo(1));
                return Result.Fail("force rollback");
            });
            Assert.That(rolledBack.IsFailed, Is.True);
        }
        Assert.That(await data.ReadShareLinkAsync(sql, seeded.Id), Is.EqualTo(before));
    }

    [Test]
    [Property("CaseId", "RP-94-DB-01")]
    public async Task DeleteForPurgedContentAsync_ShouldDeleteOnlyLinksOfPurgedTargetsAtOrBeforeCutoff()
    {
        var t = ShareLinkRepositoryTestData.T;
        var created = t.AddDays(-2);
        var trashed = t.AddDays(-1);
        var updated = t.AddDays(1);
        var fileA = await database.InsertFileAsync(
            database.MountId, null, "purged-A.txt", status: ContentLifecycleStatus.Purged,
            createdAt: created, updatedAt: updated, trashedAt: trashed,
            purgedAt: ShareLinkRepositoryTestData.AddMicroseconds(t, -1));
        var fileB = await database.InsertFileAsync(
            database.MountId, null, "purged-B.txt", status: ContentLifecycleStatus.Purged,
            createdAt: created, updatedAt: updated, trashedAt: trashed, purgedAt: t);
        var fileC = await database.InsertFileAsync(
            database.MountId, null, "purged-C.txt", status: ContentLifecycleStatus.Purged,
            createdAt: created, updatedAt: updated, trashedAt: trashed,
            purgedAt: ShareLinkRepositoryTestData.AddMicroseconds(t, 1));
        var folderP = await database.InsertFolderAsync(
            database.MountId, null, "purged-P", status: ContentLifecycleStatus.Purged,
            createdAt: created, updatedAt: updated, trashedAt: trashed, purgedAt: t);
        var trashedFile = await database.InsertFileAsync(
            database.MountId, null, "trashed.txt", status: ContentLifecycleStatus.Trashed,
            createdAt: created, updatedAt: t, trashedAt: trashed);
        var activeFile = await database.InsertFileAsync(
            database.MountId, null, "active.txt", status: ContentLifecycleStatus.Active,
            createdAt: created, updatedAt: created);

        var linkA = await data.InsertShareLinkAsync(
            fileA, ShareLinkStatus.Revoked, createdAt: created, updatedAt: t,
            revokedAt: t.AddDays(-1));
        var linkB = await data.InsertShareLinkAsync(
            fileB, ShareLinkStatus.Active, createdAt: created, updatedAt: t.AddHours(-1),
            expiresAt: t.AddHours(-1));
        var linkP = await data.InsertShareLinkAsync(
            folderP, ShareLinkStatus.Expired, createdAt: created, updatedAt: t.AddHours(-1),
            expiresAt: t.AddHours(-8));
        var linkC = await data.InsertShareLinkAsync(
            fileC, ShareLinkStatus.Revoked, createdAt: created, updatedAt: t,
            revokedAt: t.AddDays(-1));
        var linkTrashed = await data.InsertShareLinkAsync(
            trashedFile, ShareLinkStatus.Active, createdAt: created, updatedAt: created);
        var linkActive = await data.InsertShareLinkAsync(
            activeFile, ShareLinkStatus.Revoked, createdAt: t.AddYears(-2), updatedAt: t.AddYears(-1),
            revokedAt: t.AddYears(-1));

        await using var sql = await database.OpenConnectionAsync();
        var targetIds = new[]
        {
            fileA.Id, fileB.Id, fileC.Id, folderP.Id, trashedFile.Id, activeFile.Id,
        };
        var entriesBefore = await FolderRepositoryAssertions.ReadEntriesAsync(sql, targetIds);
        var fileIds = new[] { fileA.Id, fileB.Id, fileC.Id, trashedFile.Id, activeFile.Id };
        var filesBefore = new List<StoredFileRows>();
        foreach (var fileId in fileIds)
        {
            filesBefore.Add(await FileRepositoryAssertions.ReadRowsAsync(sql, fileId));
        }
        var folderCountBefore = await sql.ExecuteScalarAsync<int>(
            "SELECT COUNT(*)::int FROM folders WHERE id = @Id", new { Id = folderP.Id });
        var deletedIds = new[] { linkA.Id, linkB.Id, linkP.Id };
        var retainedIds = new[] { linkC.Id, linkTrashed.Id, linkActive.Id };

        await using (var scope = database.CreateScope())
        {
            var first = await scope.Executor.ExecuteAsync(
                ct => scope.ShareLinkCleaner.DeleteForPurgedContentAsync(t, ct));
            ShareLinkRepositoryAssertions.AssertSuccess(first);
        }

        var remaining = (await data.ReadShareLinksAsync(sql)).ToDictionary(row => row.Id);
        var outboxCount = await data.CountRowsAsync(sql, "outbox_events");
        Assert.Multiple(() =>
        {
            Assert.That(remaining.Keys.OrderBy(id => id),
                Is.EqualTo(retainedIds.OrderBy(id => id)));
            Assert.That(remaining.Keys, Has.No.Member(deletedIds[0]));
            Assert.That(remaining.Keys, Has.No.Member(deletedIds[1]));
            Assert.That(remaining.Keys, Has.No.Member(deletedIds[2]));
            Assert.That(outboxCount, Is.Zero);
        });
        Assert.That(await FolderRepositoryAssertions.ReadEntriesAsync(sql, targetIds),
            Is.EqualTo(entriesBefore));
        var filesAfter = new List<StoredFileRows>();
        foreach (var fileId in fileIds)
        {
            filesAfter.Add(await FileRepositoryAssertions.ReadRowsAsync(sql, fileId));
        }
        Assert.That(filesAfter, Is.EqualTo(filesBefore));
        Assert.That(await sql.ExecuteScalarAsync<int>(
            "SELECT COUNT(*)::int FROM folders WHERE id = @Id", new { Id = folderP.Id }),
            Is.EqualTo(folderCountBefore));

        await using (var scope = database.CreateScope())
        {
            var repeat = await scope.Executor.ExecuteAsync(
                ct => scope.ShareLinkCleaner.DeleteForPurgedContentAsync(t, ct));
            ShareLinkRepositoryAssertions.AssertSuccess(repeat);
        }
        var repeatedLinks = await data.ReadShareLinksAsync(sql);
        var repeatedEntries = await FolderRepositoryAssertions.ReadEntriesAsync(sql, targetIds);
        var repeatedOutbox = await data.CountRowsAsync(sql, "outbox_events");
        Assert.Multiple(() =>
        {
            Assert.That(repeatedLinks.Select(row => row.Id).OrderBy(id => id),
                Is.EqualTo(retainedIds.OrderBy(id => id)));
            Assert.That(repeatedEntries, Is.EqualTo(entriesBefore));
            Assert.That(repeatedOutbox, Is.Zero);
        });
    }

    [Test]
    [Property("CaseId", "RP-94-DB-02")]
    public async Task DeleteForPurgedContentAsync_WithoutActiveTransaction_ShouldThrowAndKeepLink()
    {
        var t = ShareLinkRepositoryTestData.T;
        var created = t.AddDays(-2);
        var trashed = t.AddDays(-1);
        var updated = t.AddDays(1);
        var purged = await database.InsertFileAsync(
            database.MountId, null, "purged-no-tx.txt", status: ContentLifecycleStatus.Purged,
            createdAt: created, updatedAt: updated, trashedAt: trashed, purgedAt: t);
        var seeded = await data.InsertShareLinkAsync(
            purged, ShareLinkStatus.Active, createdAt: created, updatedAt: created);
        await using var sql = await database.OpenConnectionAsync();
        var before = await data.ReadShareLinkAsync(sql, seeded.Id);
        await using var scope = database.CreateScope();
        Assert.That(scope.Context.Database.CurrentTransaction, Is.Null);

        Assert.ThrowsAsync<InvalidOperationException>(
            async () => await scope.ShareLinkCleaner.DeleteForPurgedContentAsync(t));

        Assert.That(await data.ReadShareLinkAsync(sql, seeded.Id), Is.EqualTo(before));
    }
}
