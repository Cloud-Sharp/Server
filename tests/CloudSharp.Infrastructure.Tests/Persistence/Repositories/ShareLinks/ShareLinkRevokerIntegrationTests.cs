using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using CloudSharp.Core.Domain.Common.Event;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.ShareLinks;
using Dapper;
using FluentResults;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.ShareLinks;

/// <summary>RP-92 IShareLinkRevoker의 PostgreSQL 계약이다.</summary>
[TestFixture]
[Category("Integration")]
[Category("ShareLinkRepositoryContract")]
[NonParallelizable]
public sealed class ShareLinkRevokerIntegrationTests
{
    private readonly FolderRepositoryTestDatabase database = new("cloudsharp_share_link_revoker");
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
    [Property("CaseId", "RP-92-DB-01")]
    public async Task RevokeForPurgedTargetsAsync_ShouldRevokeLiveLinksAndRegisterEventsAndAuditsOnce()
    {
        var t = ShareLinkRepositoryTestData.T;
        var created = t.AddHours(-2);
        var updated = t.AddHours(-1);
        var purgedFileF = await database.InsertFileAsync(
            database.MountId,
            null,
            "purged-F.txt",
            status: ContentLifecycleStatus.Purged,
            createdAt: t.AddHours(-3),
            updatedAt: t,
            trashedAt: t.AddHours(-2),
            purgedAt: t.AddHours(-1));
        var purgedFolder = await database.InsertFolderAsync(
            database.MountId,
            null,
            "purged-folder",
            status: ContentLifecycleStatus.Purged,
            createdAt: t.AddHours(-3),
            updatedAt: t,
            trashedAt: t.AddHours(-2),
            purgedAt: t.AddHours(-1));
        var purgedFileI = await database.InsertFileAsync(
            database.OtherMountId,
            null,
            "purged-I.txt",
            status: ContentLifecycleStatus.Purged,
            createdAt: t.AddHours(-3),
            updatedAt: t,
            trashedAt: t.AddHours(-2),
            purgedAt: t.AddHours(-1));

        var a = await data.InsertShareLinkAsync(
            purgedFileF, ShareLinkStatus.Active, title: "A", passwordHash: "password-hash-rp92-01",
            version: 3, createdAt: created, updatedAt: updated);
        var b = await data.InsertShareLinkAsync(
            purgedFileF, ShareLinkStatus.Disabled, version: 3,
            createdAt: created, updatedAt: updated, disabledAt: updated);
        var c = await data.InsertShareLinkAsync(
            purgedFileF, ShareLinkStatus.Active, version: 3,
            createdAt: created, updatedAt: updated,
            expiresAt: ShareLinkRepositoryTestData.AddMicroseconds(t, 1));
        var d = await data.InsertShareLinkAsync(
            purgedFileF, ShareLinkStatus.Active, version: 3,
            createdAt: created, updatedAt: updated, expiresAt: t);
        var e = await data.InsertShareLinkAsync(
            purgedFileF, ShareLinkStatus.Revoked, version: 3,
            createdAt: created, updatedAt: updated, revokedAt: updated);
        var g = await data.InsertShareLinkAsync(
            purgedFileF, ShareLinkStatus.Expired, version: 3,
            createdAt: created, updatedAt: updated, expiresAt: updated);
        var h = await data.InsertShareLinkAsync(
            purgedFolder, ShareLinkStatus.Active, version: 3,
            createdAt: created, updatedAt: updated);
        var i = await data.InsertShareLinkAsync(
            purgedFileI, ShareLinkStatus.Active, version: 3,
            createdAt: created, updatedAt: updated);

        var targets = new[]
        {
            ShareLinkTarget.File(FolderRepositoryTestDatabase.SpaceId, database.MountId, purgedFileF.Id),
            ShareLinkTarget.Folder(FolderRepositoryTestDatabase.SpaceId, database.MountId, purgedFolder.Id),
            ShareLinkTarget.File(FolderRepositoryTestDatabase.SpaceId, database.OtherMountId, purgedFileI.Id),
        };
        await using var sql = await database.OpenConnectionAsync();
        var before = (await data.ReadShareLinksAsync(sql)).ToDictionary(row => row.Id);
        var entryF = await FolderRepositoryAssertions.ReadEntryAsync(sql, purgedFileF.Id);
        var entryFolder = await FolderRepositoryAssertions.ReadEntryAsync(sql, purgedFolder.Id);
        var entryI = await FolderRepositoryAssertions.ReadEntryAsync(sql, purgedFileI.Id);
        var locationM = await data.ReadLocationAsync(sql, database.MountId);
        var locationN = await data.ReadLocationAsync(sql, database.OtherMountId);

        await using var scope = database.CreateScope();
        var result = await scope.Executor.ExecuteAsync(async ct =>
        {
            var first = await scope.Revoker.RevokeForPurgedTargetsAsync(targets, t, ct);
            if (first.IsFailed) return first;
            var second = await scope.Revoker.RevokeForPurgedTargetsAsync(targets, t, ct);
            if (second.IsFailed) return second;
            var saved = await scope.UnitOfWork.SaveChangesAsync(ct);
            return saved.IsSuccess ? Result.Ok() : Result.Fail(saved.Errors);
        });
        ShareLinkRepositoryAssertions.AssertSuccess(result);

        var after = (await data.ReadShareLinksAsync(sql)).ToDictionary(row => row.Id);
        var changed = new Dictionary<long, (ShareLinkRow Link, EntryRow Target, Guid SpacePublicId, Guid MountPublicId)>
        {
            [a.Id] = (after[a.Id], entryF, locationM.SpacePublicId, locationM.MountPublicId),
            [b.Id] = (after[b.Id], entryF, locationM.SpacePublicId, locationM.MountPublicId),
            [c.Id] = (after[c.Id], entryF, locationM.SpacePublicId, locationM.MountPublicId),
            [h.Id] = (after[h.Id], entryFolder, locationM.SpacePublicId, locationM.MountPublicId),
            [i.Id] = (after[i.Id], entryI, locationN.SpacePublicId, locationN.MountPublicId),
        };
        foreach (var (id, info) in changed)
        {
            Assert.That(info.Link, Is.EqualTo(before[id] with
            {
                Status = "REVOKED",
                Version = 4,
                RevokedAt = t,
                UpdatedAt = t,
            }), $"Changed share link {id}");
        }
        foreach (var id in new[] { d.Id, e.Id, g.Id })
        {
            Assert.That(after[id], Is.EqualTo(before[id]), $"Unchanged share link {id}");
        }
        Assert.That(after[b.Id].DisabledAt, Is.EqualTo(before[b.Id].DisabledAt));

        var outbox = await data.ReadOutboxAsync(sql);
        Assert.That(outbox, Has.Count.EqualTo(5));
        Assert.That(outbox.Select(row => row.EventType).Distinct(),
            Is.EqualTo(new[] { "ShareLinkRevoked" }));
        foreach (var (id, info) in changed)
        {
            var message = outbox.Single(row => row.AggregateId == id);
            Assert.Multiple(() =>
            {
                Assert.That(message.AggregatePublicId, Is.EqualTo(info.Link.PublicId));
                Assert.That(ShareLinkRepositoryAssertions.PayloadVersion(message), Is.EqualTo(4));
                Assert.That(ShareLinkRepositoryAssertions.PayloadString(message, "reason"),
                    Is.EqualTo("TARGET_PURGED"));
                Assert.That(ShareLinkRepositoryAssertions.PayloadGuid(message, "spacePublicId"),
                    Is.EqualTo(info.SpacePublicId));
                Assert.That(ShareLinkRepositoryAssertions.PayloadGuid(message, "mountPublicId"),
                    Is.EqualTo(info.MountPublicId));
            });
        }

        var audits = await data.ReadAuditAsync(sql);
        Assert.That(audits, Has.Count.EqualTo(5));
        foreach (var (id, info) in changed)
        {
            var matching = audits
                .Where(audit => ShareLinkRepositoryAssertions.ContainsIdentifier(audit, info.Link.PublicId))
                .ToArray();
            Assert.That(matching, Has.Length.EqualTo(1), $"Audit count for share link {id}");
            AssertSystemRevocationAudit(matching[0], info.Link, info.Target, info.SpacePublicId, info.MountPublicId, t);
        }
        foreach (var audit in audits)
        {
            Assert.That(changed.Values.Any(info =>
                    ShareLinkRepositoryAssertions.ContainsIdentifier(audit, info.Link.PublicId)),
                Is.True,
                $"Audit row does not belong to a changed share link: {audit.MetadataJson}");
        }
        var secrets = changed.Values
            .SelectMany(info => new[] { info.Link.TokenHash, info.Link.PasswordHash })
            .Where(secret => secret is not null)
            .Cast<string>()
            .ToArray();
        foreach (var audit in audits)
        {
            foreach (var secret in secrets)
            {
                ShareLinkRepositoryAssertions.AssertAuditDoesNotContainSecret(audit, secret);
            }
        }
    }

    [Test]
    [Property("CaseId", "RP-92-DB-04")]
    public async Task RevokeForPurgedTargetsAsync_ShouldNotRescanTrackedRowsPerLink()
    {
        const int linkCount = 5;
        var t = ShareLinkRepositoryTestData.T;
        var file = await database.InsertFileAsync(
            database.MountId, null, "purged-many.txt", status: ContentLifecycleStatus.Purged,
            createdAt: t.AddHours(-3), updatedAt: t, trashedAt: t.AddHours(-2), purgedAt: t.AddHours(-1));
        for (var index = 0; index < linkCount; index++)
        {
            await data.InsertShareLinkAsync(file, version: 3, createdAt: t.AddHours(-2), updatedAt: t.AddHours(-1));
        }

        var target = ShareLinkTarget.File(FolderRepositoryTestDatabase.SpaceId, database.MountId, file.Id);
        var scans = 0;
        var scansWhileRevoking = -1;
        bool? autoDetectAfterRevoking = null;
        await using var scope = database.CreateScope();
        scope.Context.ChangeTracker.DetectingAllChanges += (_, _) => scans++;
        var result = await scope.Executor.ExecuteAsync(async ct =>
        {
            scans = 0;
            var revoked = await scope.Revoker.RevokeForPurgedTargetsAsync([target], t, ct);
            scansWhileRevoking = scans;
            autoDetectAfterRevoking = scope.Context.ChangeTracker.AutoDetectChangesEnabled;
            if (revoked.IsFailed) return revoked;
            var saved = await scope.UnitOfWork.SaveChangesAsync(ct);
            return saved.IsSuccess ? Result.Ok() : Result.Fail(saved.Errors);
        });

        ShareLinkRepositoryAssertions.AssertSuccess(result);
        var rows = await data.ReadShareLinksAsync();
        Assert.Multiple(() =>
        {
            Assert.That(scansWhileRevoking, Is.Zero);
            Assert.That(autoDetectAfterRevoking, Is.True);
            Assert.That(rows, Has.Count.EqualTo(linkCount));
            Assert.That(rows.Select(row => (row.Status, row.Version, row.RevokedAt)),
                Is.All.EqualTo(("REVOKED", 4L, (DateTimeOffset?)t)));
        });
    }

    [Test]
    [Property("CaseId", "RP-92-DB-02")]
    public async Task RevokeForPurgedTargetsAsync_ShouldRollBackStaleVersionThenCommitRetry()
    {
        var t = ShareLinkRepositoryTestData.T;
        var created = t.AddHours(-2);
        var updated = t.AddHours(-1);
        var purgedFile = await database.InsertFileAsync(
            database.MountId,
            null,
            "revoker-race.txt",
            status: ContentLifecycleStatus.Purged,
            createdAt: t.AddHours(-3),
            updatedAt: t,
            trashedAt: t.AddHours(-2),
            purgedAt: t.AddHours(-1));
        var seeded = await data.InsertShareLinkAsync(
            purgedFile,
            ShareLinkStatus.Active,
            title: "Before disable",
            version: 3,
            createdAt: created,
            updatedAt: updated);
        var target = ShareLinkTarget.File(
            FolderRepositoryTestDatabase.SpaceId, database.MountId, purgedFile.Id);
        await using var sql = await database.OpenConnectionAsync();
        var location = await data.ReadLocationAsync(sql, database.MountId);
        var entry = await FolderRepositoryAssertions.ReadEntryAsync(sql, purgedFile.Id);
        var aRegistered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var bCommitted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var scopeA = database.CreateScope();
        await using var scopeB = database.CreateScope();

        var aTask = scopeA.Executor.ExecuteAsync(async ct =>
        {
            var revoked = await scopeA.Revoker.RevokeForPurgedTargetsAsync([target], t, ct);
            if (revoked.IsFailed) return revoked;
            aRegistered.TrySetResult();
            await bCommitted.Task.WaitAsync(FolderRepositoryTestDatabase.Timeout, ct);
            var saved = await scopeA.UnitOfWork.SaveChangesAsync(ct);
            return saved.IsSuccess
                ? Result.Fail("A's stale save unexpectedly succeeded.")
                : Result.Fail(saved.Errors);
        });
        var bTask = RunCompetingDisableAsync(scopeB, seeded.Id, location, aRegistered.Task, bCommitted, t);
        try
        {
            var aResult = await aTask.WaitAsync(FolderRepositoryTestDatabase.Timeout);
            var bResult = await bTask.WaitAsync(FolderRepositoryTestDatabase.Timeout);
            ShareLinkRepositoryAssertions.AssertSuccess(bResult);
            ShareLinkRepositoryAssertions.AssertPreconditionFailed(aResult);
        }
        finally
        {
            bCommitted.TrySetResult();
        }

        var afterFirst = await data.ReadShareLinkAsync(sql, seeded.Id);
        var outboxAfterFirst = await data.ReadOutboxAsync(sql);
        var auditsAfterFirst = await data.ReadAuditAsync(sql);
        Assert.Multiple(() =>
        {
            Assert.That(afterFirst.Status, Is.EqualTo("DISABLED"));
            Assert.That(afterFirst.Version, Is.EqualTo(4));
            Assert.That(afterFirst.DisabledAt, Is.EqualTo(t));
            Assert.That(afterFirst.RevokedAt, Is.Null);
            Assert.That(outboxAfterFirst.Count(row => row.EventType == "ShareLinkRevoked"), Is.Zero);
            Assert.That(outboxAfterFirst.Count(row => row.EventType == "ShareLinkDisabled"), Is.EqualTo(1));
            Assert.That(auditsAfterFirst, Is.Empty);
        });

        var retry = await scopeA.Executor.ExecuteAsync(async ct =>
        {
            var revoked = await scopeA.Revoker.RevokeForPurgedTargetsAsync([target], t, ct);
            if (revoked.IsFailed) return revoked;
            var saved = await scopeA.UnitOfWork.SaveChangesAsync(ct);
            return saved.IsSuccess ? Result.Ok() : Result.Fail(saved.Errors);
        });
        ShareLinkRepositoryAssertions.AssertSuccess(retry);

        var finalRow = await data.ReadShareLinkAsync(sql, seeded.Id);
        var outbox = await data.ReadOutboxAsync(sql);
        var audits = await data.ReadAuditAsync(sql);
        Assert.Multiple(() =>
        {
            Assert.That(finalRow.Status, Is.EqualTo("REVOKED"));
            Assert.That(finalRow.Version, Is.EqualTo(5));
            Assert.That(finalRow.RevokedAt, Is.EqualTo(t));
            Assert.That(finalRow.DisabledAt, Is.EqualTo(t));
            Assert.That(outbox.Count(row => row.EventType == "ShareLinkRevoked"), Is.EqualTo(1));
            Assert.That(outbox.Count(row => row.EventType == "ShareLinkDisabled"), Is.EqualTo(1));
            Assert.That(audits, Has.Count.EqualTo(1));
        });
        var revokedEvent = outbox.Single(row => row.EventType == "ShareLinkRevoked");
        Assert.Multiple(() =>
        {
            Assert.That(revokedEvent.AggregateId, Is.EqualTo(seeded.Id));
            Assert.That(ShareLinkRepositoryAssertions.PayloadVersion(revokedEvent), Is.EqualTo(5));
            Assert.That(ShareLinkRepositoryAssertions.PayloadString(revokedEvent, "reason"),
                Is.EqualTo("TARGET_PURGED"));
        });
        AssertSystemRevocationAudit(
            audits.Single(), finalRow, entry, location.SpacePublicId, location.MountPublicId, t);
        foreach (var secret in new[] { finalRow.TokenHash, finalRow.PasswordHash }.Where(value => value is not null))
        {
            ShareLinkRepositoryAssertions.AssertAuditDoesNotContainSecret(audits.Single(), secret);
        }
    }

    [Test]
    [Property("CaseId", "RP-92-DB-03")]
    public async Task RevokeForPurgedTargetsAsync_WhenAuditInsertRejected_ShouldRollBackEverything()
    {
        var t = ShareLinkRepositoryTestData.T;
        var purgedFolder = await database.InsertFolderAsync(
            database.MountId,
            null,
            "audit-failure-folder",
            status: ContentLifecycleStatus.Purged,
            createdAt: t.AddHours(-3),
            updatedAt: t,
            trashedAt: t.AddHours(-2),
            purgedAt: t.AddHours(-1));
        var seeded = await data.InsertShareLinkAsync(
            purgedFolder,
            ShareLinkStatus.Active,
            version: 3,
            createdAt: t.AddHours(-2),
            updatedAt: t.AddHours(-1));
        var target = ShareLinkTarget.Folder(
            FolderRepositoryTestDatabase.SpaceId, database.MountId, purgedFolder.Id);
        await using var sql = await database.OpenConnectionAsync();
        var before = await data.ReadShareLinkAsync(sql, seeded.Id);
        await sql.ExecuteAsync("DROP TRIGGER IF EXISTS trg_test_reject_audit_insert ON audit_events");
        await sql.ExecuteAsync("DROP FUNCTION IF EXISTS fn_test_reject_audit_insert()");
        await sql.ExecuteAsync("""
            CREATE FUNCTION fn_test_reject_audit_insert() RETURNS trigger AS $$
            BEGIN
                RAISE EXCEPTION 'test audit insert rejection' USING ERRCODE = '23514';
            END;
            $$ LANGUAGE plpgsql;
            CREATE TRIGGER trg_test_reject_audit_insert
                BEFORE INSERT ON audit_events
                FOR EACH ROW EXECUTE FUNCTION fn_test_reject_audit_insert();
            """);
        try
        {
            await using var scope = database.CreateScope();
            Result<int>? savedOutcome = null;
            var transactionResult = await scope.Executor.ExecuteAsync(async ct =>
            {
                var revoked = await scope.Revoker.RevokeForPurgedTargetsAsync([target], t, ct);
                if (revoked.IsFailed) return revoked;
                var saved = await scope.UnitOfWork.SaveChangesAsync(ct);
                savedOutcome = saved;
                return saved.IsSuccess
                    ? Result.Fail("Audit insert trigger must reject the save.")
                    : Result.Fail(saved.Errors);
            });
            Assert.Multiple(() =>
            {
                Assert.That(savedOutcome, Is.Not.Null);
                Assert.That(savedOutcome!.IsFailed, Is.True,
                    "Audit persistence failure must fail the save.");
                Assert.That(transactionResult.IsFailed, Is.True);
            });

            var after = await data.ReadShareLinkAsync(sql, seeded.Id);
            var outbox = await data.ReadOutboxAsync(sql);
            var audits = await data.ReadAuditAsync(sql);
            Assert.Multiple(() =>
            {
                Assert.That(after, Is.EqualTo(before));
                Assert.That(after.Status, Is.EqualTo("ACTIVE"));
                Assert.That(after.Version, Is.EqualTo(3));
                Assert.That(after.RevokedAt, Is.Null);
                Assert.That(outbox.Count(row => row.EventType == "ShareLinkRevoked"), Is.Zero);
                Assert.That(audits, Is.Empty);
            });
        }
        finally
        {
            await sql.ExecuteAsync("DROP TRIGGER IF EXISTS trg_test_reject_audit_insert ON audit_events");
            await sql.ExecuteAsync("DROP FUNCTION IF EXISTS fn_test_reject_audit_insert()");
        }
    }

    private async Task<Result> RunCompetingDisableAsync(
        FolderRepositoryScope scope,
        long shareLinkId,
        (Guid SpacePublicId, Guid MountPublicId) location,
        Task aRegistered,
        TaskCompletionSource bCommitted,
        DateTimeOffset now)
    {
        try
        {
            await aRegistered.WaitAsync(FolderRepositoryTestDatabase.Timeout);
            return await scope.Executor.ExecuteAsync(async ct =>
            {
                var row = await scope.Context.ShareLinks.AsNoTracking()
                    .SingleAsync(link => link.Id == shareLinkId, ct);
                var link = row.ToDomain(new ContentLocation(location.SpacePublicId, location.MountPublicId));
                var disabled = link.Disable(now);
                if (disabled.IsFailed) return disabled;
                var registered = await scope.ShareLinks.UpdateAsync(link, 3, ct);
                if (registered.IsFailed) return registered;
                var saved = await scope.UnitOfWork.SaveChangesAsync(ct);
                return saved.IsSuccess ? Result.Ok() : Result.Fail(saved.Errors);
            });
        }
        finally
        {
            bCommitted.TrySetResult();
        }
    }

    private static void AssertSystemRevocationAudit(
        ShareLinkAuditRow audit,
        ShareLinkRow link,
        EntryRow target,
        Guid spacePublicId,
        Guid mountPublicId,
        DateTimeOffset occurredAt)
    {
        ShareLinkRepositoryAssertions.AssertSystemAudit(audit, occurredAt);
        ShareLinkRepositoryAssertions.AssertAuditReferences(
            audit, link, target, spacePublicId, mountPublicId);
    }
}
