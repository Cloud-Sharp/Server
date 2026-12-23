using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using CloudSharp.Core.Domain.Common.Event;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.ShareLinks;
using CloudSharp.Core.Domain.Spaces;
using FluentResults;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.ShareLinks;

/// <summary>RP-91 IShareLinkMaintenanceReader의 PostgreSQL 계약이다.</summary>
[TestFixture]
[Category("Integration")]
[Category("ShareLinkRepositoryContract")]
[NonParallelizable]
public sealed class ShareLinkMaintenanceReaderIntegrationTests
{
    private readonly FolderRepositoryTestDatabase database = new("cloudsharp_share_link_maintenance");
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
    [Property("CaseId", "RP-91-DB-01")]
    public async Task ReadDueAsync_ShouldOrderAndLimitStoredActiveOrDisabledLinksWithLocations()
    {
        var t = ShareLinkRepositoryTestData.T;
        var created = t.AddDays(-2);
        await data.SetSpaceStatusAsync(FolderRepositoryTestDatabase.OtherSpaceId, SpaceStatus.Deleting);
        await data.SetMountStatusAsync(database.OtherMountId, MountStatus.Archived);

        var targetA = await database.InsertFileAsync(database.ForeignMountId, null, "a.txt");
        var targetB = await database.InsertFileAsync(database.OtherMountId, null, "b.txt");
        var targetC = await database.InsertFileAsync(database.MountId, null, "c.txt",
            status: CloudSharp.Core.Domain.DirectoryEntries.ContentLifecycleStatus.Trashed);
        var targetD = await database.InsertFileAsync(database.MountId, null, "d.txt");
        var targetE = await database.InsertFileAsync(database.MountId, null, "e.txt");
        var targetExpired = await database.InsertFileAsync(database.MountId, null, "ended-expired.txt");
        var targetRevoked = await database.InsertFileAsync(database.MountId, null, "ended-revoked.txt");
        var targetNoExpiry = await database.InsertFileAsync(database.MountId, null, "no-expiry.txt");

        var a = await data.InsertShareLinkAsync(
            targetA,
            ShareLinkStatus.Disabled,
            expiresAt: t.AddHours(-1),
            version: 3,
            createdAt: created,
            updatedAt: t,
            disabledAt: t.AddDays(-1),
            id: 2);
        var b = await data.InsertShareLinkAsync(
            targetB,
            ShareLinkStatus.Active,
            expiresAt: t.AddMinutes(-30),
            version: 3,
            createdAt: created,
            updatedAt: t,
            id: 3);
        var c = await data.InsertShareLinkAsync(
            targetC,
            ShareLinkStatus.Active,
            expiresAt: t.AddMinutes(-30),
            version: 3,
            createdAt: created,
            updatedAt: t,
            id: 4);
        var d = await data.InsertShareLinkAsync(
            targetD,
            ShareLinkStatus.Active,
            expiresAt: t,
            version: 3,
            createdAt: created,
            updatedAt: t,
            id: 1);
        var e = await data.InsertShareLinkAsync(
            targetE,
            ShareLinkStatus.Active,
            expiresAt: ShareLinkRepositoryTestData.AddMicroseconds(t, 1),
            version: 3,
            createdAt: created,
            updatedAt: t,
            id: 5);
        await data.InsertShareLinkAsync(
            targetExpired,
            ShareLinkStatus.Expired,
            expiresAt: t.AddHours(-2),
            version: 3,
            createdAt: created,
            updatedAt: t,
            id: 6);
        await data.InsertShareLinkAsync(
            targetRevoked,
            ShareLinkStatus.Revoked,
            expiresAt: t.AddHours(-2),
            version: 3,
            createdAt: created,
            updatedAt: t,
            revokedAt: t.AddHours(-1),
            id: 7);
        await data.InsertShareLinkAsync(
            targetNoExpiry,
            ShareLinkStatus.Active,
            expiresAt: null,
            version: 3,
            createdAt: created,
            updatedAt: t,
            id: 8);

        await using var sql = await database.OpenConnectionAsync();
        var rows = (await data.ReadShareLinksAsync(sql)).ToDictionary(row => row.Id);
        await using var scope = database.CreateScope();

        var batchThree = ShareLinkRepositoryAssertions.RequireSuccess(
            await scope.ShareLinkMaintenance.ReadDueAsync(t, 3));
        var batchTen = ShareLinkRepositoryAssertions.RequireSuccess(
            await scope.ShareLinkMaintenance.ReadDueAsync(t, 10));

        Assert.Multiple(() =>
        {
            Assert.That(batchThree.Select(link => link.Id), Is.EqualTo(new[] { a.Id, b.Id, c.Id }));
            Assert.That(batchTen.Select(link => link.Id), Is.EqualTo(new[] { a.Id, b.Id, c.Id, d.Id }));
            Assert.That(batchTen.Select(link => link.Id), Has.No.Member(e.Id));
        });
        foreach (var link in batchThree.Concat(batchTen))
        {
            var row = rows[link.Id];
            var (spacePublicId, mountPublicId) = await data.ReadLocationAsync(sql, row.MountId);
            ShareLinkRepositoryAssertions.AssertLinkMatchesRow(
                link, row, new ContentLocation(spacePublicId, mountPublicId));
        }
        ShareLinkRepositoryAssertions.AssertNoTracking(scope);
    }

    [Test]
    [Property("CaseId", "RP-91-DB-02")]
    public async Task ReadDueAsync_ShouldNotBlockAndExpireSkipLinksChangedBeforeSave()
    {
        var t = ShareLinkRepositoryTestData.T;
        var created = t.AddDays(-2);
        var target1 = await database.InsertFileAsync(database.MountId, null, "due-1.txt");
        var target2 = await database.InsertFileAsync(database.MountId, null, "due-2.txt");
        var target3 = await database.InsertFileAsync(database.OtherMountId, null, "due-3.txt");
        var l1 = await data.InsertShareLinkAsync(
            target1, ShareLinkStatus.Active, expiresAt: t, version: 3,
            createdAt: created, updatedAt: created, id: 1);
        var l2 = await data.InsertShareLinkAsync(
            target2, ShareLinkStatus.Active, expiresAt: t, version: 3,
            createdAt: created, updatedAt: created, id: 2);
        var l3 = await data.InsertShareLinkAsync(
            target3, ShareLinkStatus.Disabled, expiresAt: t, version: 3,
            createdAt: created, updatedAt: created, disabledAt: created, id: 3);

        await using var sql = await database.OpenConnectionAsync();
        var rows = (await data.ReadShareLinksAsync(sql)).ToDictionary(row => row.Id);
        var location2 = await data.ReadLocationAsync(sql, database.MountId);
        var location3 = await data.ReadLocationAsync(sql, database.OtherMountId);
        await using var scopeA = database.CreateScope();
        await using var scopeB = database.CreateScope();
        var savedB = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseB = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var revokeAt = t.AddSeconds(-1);
        var bTask = scopeB.Executor.ExecuteAsync(async ct =>
        {
            var row = await scopeB.Context.ShareLinks.AsNoTracking()
                .SingleAsync(link => link.Id == l2.Id, ct);
            var link = row.ToDomain(new ContentLocation(location2.SpacePublicId, location2.MountPublicId));
            var revoked = link.Revoke(revokeAt);
            if (revoked.IsFailed) return revoked;
            var registered = await scopeB.ShareLinks.UpdateAsync(link, 3, ct);
            if (registered.IsFailed) return registered;
            var saveResult = await scopeB.UnitOfWork.SaveChangesAsync(ct);
            if (saveResult.IsFailed) return Result.Fail(saveResult.Errors);
            savedB.TrySetResult();
            await releaseB.Task.WaitAsync(FolderRepositoryTestDatabase.Timeout, ct);
            return Result.Ok();
        });

        List<ShareLink> due;
        try
        {
            await savedB.Task.WaitAsync(FolderRepositoryTestDatabase.Timeout);
            var dueResult = await scopeA.ShareLinkMaintenance.ReadDueAsync(t, 3)
                .WaitAsync(FolderRepositoryTestDatabase.Timeout);
            due = ShareLinkRepositoryAssertions.RequireSuccess(dueResult).ToList();
            Assert.Multiple(() =>
            {
                Assert.That(due.Select(link => link.Id), Is.EqualTo(new[] { l1.Id, l2.Id, l3.Id }));
                Assert.That(due.Single(link => link.Id == l2.Id).Version, Is.EqualTo(3));
                Assert.That(due.Single(link => link.Id == l2.Id).Status, Is.EqualTo(ShareLinkStatus.Active));
            });
            releaseB.TrySetResult();
            var bResult = await bTask.WaitAsync(FolderRepositoryTestDatabase.Timeout);
            ShareLinkRepositoryAssertions.AssertSuccess(bResult);
        }
        finally
        {
            releaseB.TrySetResult();
            try
            {
                await bTask.WaitAsync(FolderRepositoryTestDatabase.Timeout);
            }
            catch (Exception)
            {
                // 실패한 테스트 정리 중 원래 실패를 가리지 않는다.
            }
        }

        await using var scopeProcess = database.CreateScope();
        foreach (var observed in due)
        {
            var expectedVersion = observed.Version;
            var expired = observed.Expire(t);
            Assert.That(expired.IsSuccess, Is.True, expired.ToString());
            var result = await scopeProcess.Executor.ExecuteAsync(async ct =>
            {
                var registered = await scopeProcess.ShareLinks.UpdateAsync(observed, expectedVersion, ct);
                if (registered.IsFailed) return registered;
                var saved = await scopeProcess.UnitOfWork.SaveChangesAsync(ct);
                return saved.IsSuccess ? Result.Ok() : Result.Fail(saved.Errors);
            });
            if (observed.Id == l2.Id)
            {
                ShareLinkRepositoryAssertions.AssertPreconditionFailed(result);
            }
            else
            {
                ShareLinkRepositoryAssertions.AssertSuccess(result);
            }
        }

        var finalRows = (await data.ReadShareLinksAsync(sql)).ToDictionary(row => row.Id);
        var outbox = await data.ReadOutboxAsync(sql);
        Assert.Multiple(() =>
        {
            Assert.That(finalRows[l1.Id].Status, Is.EqualTo("EXPIRED"));
            Assert.That(finalRows[l1.Id].Version, Is.EqualTo(4));
            Assert.That(finalRows[l3.Id].Status, Is.EqualTo("EXPIRED"));
            Assert.That(finalRows[l3.Id].Version, Is.EqualTo(4));
            Assert.That(finalRows[l2.Id].Status, Is.EqualTo("REVOKED"));
            Assert.That(finalRows[l2.Id].Version, Is.EqualTo(4));
            Assert.That(finalRows[l2.Id].RevokedAt, Is.EqualTo(revokeAt));
            Assert.That(outbox, Has.Count.EqualTo(3));
            Assert.That(outbox.Count(row => row.EventType == "ShareLinkRevoked"), Is.EqualTo(1));
            Assert.That(outbox.Single(row => row.EventType == "ShareLinkRevoked").AggregateId,
                Is.EqualTo(l2.Id));
            var expiredEvents = outbox.Where(row => row.EventType == "ShareLinkExpired").ToArray();
            Assert.That(expiredEvents.Select(row => row.AggregateId),
                Is.EquivalentTo(new[] { l1.Id, l3.Id }));
            Assert.That(expiredEvents.Select(row => row.AggregateId), Has.No.Member(l2.Id));
        });
        foreach (var expiredEvent in outbox.Where(row => row.EventType == "ShareLinkExpired"))
        {
            var linkId = expiredEvent.AggregateId!.Value;
            var row = finalRows[linkId];
            var (spacePublicId, mountPublicId) = await data.ReadLocationAsync(sql, row.MountId);
            Assert.Multiple(() =>
            {
                Assert.That(ShareLinkRepositoryAssertions.PayloadVersion(expiredEvent), Is.EqualTo(4));
                Assert.That(ShareLinkRepositoryAssertions.PayloadGuid(expiredEvent, "spacePublicId"),
                    Is.EqualTo(spacePublicId));
                Assert.That(ShareLinkRepositoryAssertions.PayloadGuid(expiredEvent, "mountPublicId"),
                    Is.EqualTo(mountPublicId));
            });
        }

        var rerun = ShareLinkRepositoryAssertions.RequireSuccess(
            await scopeA.ShareLinkMaintenance.ReadDueAsync(t, 3));
        Assert.That(rerun, Is.Empty);
    }
}
