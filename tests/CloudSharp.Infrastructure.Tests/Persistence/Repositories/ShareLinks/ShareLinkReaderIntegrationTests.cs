using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.ShareLinks;
using Dapper;
using FluentResults;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.ShareLinks;

/// <summary>RP-82 IShareLinkReader의 PostgreSQL 계약이다.</summary>
[TestFixture]
[Category("Integration")]
[Category("ShareLinkRepositoryContract")]
[NonParallelizable]
public sealed class ShareLinkReaderIntegrationTests
{
    private readonly FolderRepositoryTestDatabase database = new("cloudsharp_share_link_reader");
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
    [Property("CaseId", "RP-82-DB-01")]
    public async Task ReadAsync_ShouldMapEveryFieldTargetCreatorAndLocationWithOneCommand()
    {
        await data.SetUserProfileAsync(FolderRepositoryTestDatabase.UserId, "Creator One", "creator-login");
        var targetFile = await database.InsertFileAsync(database.MountId, null, "shared-file.txt");
        var targetFolder = await database.InsertFolderAsync(database.MountId, null, "shared-folder");
        var fileLink = await data.InsertShareLinkAsync(
            targetFile,
            ShareLinkStatus.Disabled,
            title: "Quarterly report",
            passwordHash: "password-hash-rp82-01",
            expiresAt: ShareLinkRepositoryTestData.T.AddDays(2),
            allowPreview: true,
            allowDownload: false,
            maxDownloadCount: 5,
            downloadAttemptCount: 7,
            downloadCompletedCount: 3,
            version: 4,
            createdAt: ShareLinkRepositoryTestData.T.AddHours(-2),
            updatedAt: ShareLinkRepositoryTestData.T.AddHours(-1),
            lastAccessedAt: ShareLinkRepositoryTestData.T.AddMinutes(-30),
            disabledAt: ShareLinkRepositoryTestData.T.AddHours(-1));
        var folderLink = await data.InsertShareLinkAsync(
            targetFolder,
            status: ShareLinkStatus.Active,
            version: 2,
            createdAt: ShareLinkRepositoryTestData.T.AddHours(-2),
            updatedAt: ShareLinkRepositoryTestData.T.AddHours(-2));

        await using var sql = await database.OpenConnectionAsync();
        var fileRow = await data.ReadShareLinkAsync(sql, fileLink.Id);
        var folderRow = await data.ReadShareLinkAsync(sql, folderLink.Id);
        var fileEntry = await FolderRepositoryAssertions.ReadEntryAsync(sql, targetFile.Id);
        var folderEntry = await FolderRepositoryAssertions.ReadEntryAsync(sql, targetFolder.Id);
        var creator = await data.ReadUserAsync(sql, FolderRepositoryTestDatabase.UserId);
        var (spacePublicId, mountPublicId) = await data.ReadLocationAsync(sql, database.MountId);

        await using var scope = database.CreateScope();
        Assert.That(scope.Context.Database.CurrentTransaction, Is.Null);
        using var recorder = new NpgsqlCommandRecorder();

        var fileFirst = await ReadOnceAsync(scope, recorder, fileLink.PublicId);
        var fileSecond = await ReadOnceAsync(scope, recorder, fileLink.PublicId);
        var folderFirst = await ReadOnceAsync(scope, recorder, folderLink.PublicId);
        var folderSecond = await ReadOnceAsync(scope, recorder, folderLink.PublicId);

        Assert.That(fileFirst, Is.Not.Null);
        Assert.That(folderFirst, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(fileSecond, Is.Not.Null);
            Assert.That(folderSecond, Is.Not.Null);
            Assert.That(fileFirst, Is.Not.SameAs(fileSecond));
            Assert.That(fileFirst!.Link, Is.Not.SameAs(fileSecond!.Link));
            Assert.That(folderFirst, Is.Not.SameAs(folderSecond));
            Assert.That(folderFirst!.Link, Is.Not.SameAs(folderSecond!.Link));
            Assert.That(fileFirst.Link.Target.FileId, Is.EqualTo(targetFile.Id));
            Assert.That(fileFirst.Link.Target.FolderId, Is.Null);
            Assert.That(folderFirst.Link.Target.FolderId, Is.EqualTo(targetFolder.Id));
            Assert.That(folderFirst.Link.Target.FileId, Is.Null);
        });
        foreach (var snapshot in new[] { fileFirst!, fileSecond!, folderFirst!, folderSecond! })
        {
            var isFile = snapshot.Link.Target.Type == ShareLinkTargetType.File;
            ShareLinkRepositoryAssertions.AssertReadSnapshotMatchesRow(
                snapshot,
                isFile ? fileRow : folderRow,
                isFile ? fileEntry : folderEntry,
                creator,
                spacePublicId,
                mountPublicId);
        }

        ShareLinkRepositoryAssertions.AssertNoTracking(scope);
    }

    [Test]
    [Property("CaseId", "RP-82-DB-02")]
    public async Task ReadAsync_ShouldReturnStoredStatusesTargetStatusesAndNullDisplayName()
    {
        await data.SetUserProfileAsync(FolderRepositoryTestDatabase.UserId, displayName: null, userName: "login-name");
        await data.SetMountStatusAsync(database.MountId, MountStatus.Archived);

        var activeTarget = await database.InsertFileAsync(database.MountId, null, "active.txt");
        var trashingTarget = await database.InsertFileAsync(
            database.MountId, null, "trashing.txt", status: ContentLifecycleStatus.Trashing);
        var purgedTarget = await database.InsertFileAsync(
            database.MountId,
            null,
            "purged.txt",
            status: ContentLifecycleStatus.Purged,
            createdAt: ShareLinkRepositoryTestData.T.AddHours(-2),
            updatedAt: ShareLinkRepositoryTestData.T.AddHours(-1),
            trashedAt: ShareLinkRepositoryTestData.T.AddMinutes(-90),
            purgedAt: ShareLinkRepositoryTestData.T.AddHours(-1));
        var trashedTarget = await database.InsertFileAsync(
            database.MountId,
            null,
            "trashed.txt",
            status: ContentLifecycleStatus.Trashed,
            createdAt: ShareLinkRepositoryTestData.T.AddHours(-2),
            updatedAt: ShareLinkRepositoryTestData.T.AddHours(-1),
            trashedAt: ShareLinkRepositoryTestData.T.AddHours(-1));
        var restoringTarget = await database.InsertFileAsync(
            database.MountId,
            null,
            "restoring.txt",
            status: ContentLifecycleStatus.Restoring,
            createdAt: ShareLinkRepositoryTestData.T.AddHours(-2),
            updatedAt: ShareLinkRepositoryTestData.T.AddHours(-1),
            trashedAt: ShareLinkRepositoryTestData.T.AddHours(-1));

        var t = ShareLinkRepositoryTestData.T;
        var seeds = new (SeededShareLink Link, SeededEntry Target, ShareLinkStatus Status, ContentLifecycleStatus TargetStatus)[]
        {
            (await data.InsertShareLinkAsync(activeTarget, ShareLinkStatus.Active,
                createdAt: t.AddHours(-2), updatedAt: t.AddHours(-2)),
                activeTarget, ShareLinkStatus.Active, ContentLifecycleStatus.Active),
            (await data.InsertShareLinkAsync(trashingTarget, ShareLinkStatus.Disabled,
                createdAt: t.AddHours(-2), updatedAt: t.AddHours(-1), disabledAt: t.AddHours(-1)),
                trashingTarget, ShareLinkStatus.Disabled, ContentLifecycleStatus.Trashing),
            (await data.InsertShareLinkAsync(purgedTarget, ShareLinkStatus.Revoked,
                createdAt: t.AddHours(-2), updatedAt: t.AddHours(-1), revokedAt: t.AddHours(-1)),
                purgedTarget, ShareLinkStatus.Revoked, ContentLifecycleStatus.Purged),
            (await data.InsertShareLinkAsync(trashedTarget, ShareLinkStatus.Expired,
                createdAt: t.AddHours(-2), updatedAt: t.AddHours(-1),
                expiresAt: t.AddHours(-1)),
                trashedTarget, ShareLinkStatus.Expired, ContentLifecycleStatus.Trashed),
            (await data.InsertShareLinkAsync(restoringTarget, ShareLinkStatus.Active,
                createdAt: t.AddHours(-2), updatedAt: t.AddHours(-1),
                expiresAt: t.AddHours(-1)),
                restoringTarget, ShareLinkStatus.Active, ContentLifecycleStatus.Restoring),
        };

        await using var sql = await database.OpenConnectionAsync();
        var rows = (await data.ReadShareLinksAsync(sql)).ToDictionary(row => row.Id);
        var entries = new Dictionary<long, EntryRow>();
        foreach (var seed in seeds)
        {
            entries[seed.Target.Id] = await FolderRepositoryAssertions.ReadEntryAsync(sql, seed.Target.Id);
        }

        var creator = await data.ReadUserAsync(sql, FolderRepositoryTestDatabase.UserId);
        var (spacePublicId, mountPublicId) = await data.ReadLocationAsync(sql, database.MountId);
        await using var scope = database.CreateScope();

        foreach (var seed in seeds)
        {
            var snapshot = ShareLinkRepositoryAssertions.RequireSuccess(
                await scope.ShareLinkReader.ReadAsync(database.MountId, seed.Link.PublicId));
            Assert.That(snapshot, Is.Not.Null);
            ShareLinkRepositoryAssertions.AssertReadSnapshotMatchesRow(
                snapshot!, rows[seed.Link.Id], entries[seed.Target.Id], creator, spacePublicId, mountPublicId);
            Assert.Multiple(() =>
            {
                Assert.That(snapshot!.Link.Status, Is.EqualTo(seed.Status));
                Assert.That(snapshot.Target.Status, Is.EqualTo(seed.TargetStatus));
                Assert.That(snapshot.CreatedByDisplayName, Is.Null);
            });
        }
    }

    [Test]
    [Property("CaseId", "RP-82-DB-03")]
    public async Task ReadAsync_ShouldReturnSuccessNullForOtherMountAndMissingPublicId()
    {
        var target = await database.InsertFileAsync(database.OtherMountId, null, "other-mount.txt");
        var otherLink = await data.InsertShareLinkAsync(target);

        await using var scope = database.CreateScope();
        var wrongMount = await scope.ShareLinkReader.ReadAsync(database.MountId, otherLink.PublicId);
        var missing = await scope.ShareLinkReader.ReadAsync(database.OtherMountId, Guid.CreateVersion7());

        Assert.Multiple(() =>
        {
            Assert.That(wrongMount.IsSuccess, Is.True, wrongMount.ToString());
            Assert.That(wrongMount.Value, Is.Null);
            Assert.That(missing.IsSuccess, Is.True, missing.ToString());
            Assert.That(missing.Value, Is.Null);
        });
    }

    [Test]
    [Property("CaseId", "RP-82-DB-04")]
    public async Task ReadAsync_ShouldNotLockAndUpdateShouldConflictThenRetryWithFreshVersion()
    {
        var target = await database.InsertFileAsync(database.MountId, null, "conflict.txt");
        var t = ShareLinkRepositoryTestData.T;
        var seeded = await data.InsertShareLinkAsync(
            target,
            ShareLinkStatus.Active,
            title: "Original title",
            version: 3,
            createdAt: t.AddHours(-2),
            updatedAt: t.AddHours(-1));
        const string newTitle = "Updated title";
        var aRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var bCommitted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var scopeA = database.CreateScope();
        await using var scopeB = database.CreateScope();
        var aFirstTask = scopeA.Executor.ExecuteAsync(async ct =>
        {
            var read = await scopeA.ShareLinkReader.ReadAsync(database.MountId, seeded.PublicId, ct);
            if (read.IsFailed) return Result.Fail(read.Errors);
            if (read.Value is null) return Result.Fail("The link was not found.");
            var link = read.Value.Link;
            aRead.TrySetResult();
            await bCommitted.Task.WaitAsync(FolderRepositoryTestDatabase.Timeout, ct);
            var expectedVersion = link.Version;
            var changed = link.UpdatePolicy(link.Policy with { Title = newTitle }, t);
            if (changed.IsFailed) return changed;
            var registered = await scopeA.ShareLinks.UpdateAsync(link, expectedVersion, ct);
            if (registered.IsFailed) return registered;
            var saved = await scopeA.UnitOfWork.SaveChangesAsync(ct);
            return saved.IsSuccess ? Result.Ok() : Result.Fail(saved.Errors);
        });
        var bTask = RunCompetingDisableAsync(scopeB, seeded.PublicId, aRead.Task, bCommitted, t);

        try
        {
            var firstSave = await aFirstTask.WaitAsync(FolderRepositoryTestDatabase.Timeout);
            var bResult = await bTask.WaitAsync(FolderRepositoryTestDatabase.Timeout);
            ShareLinkRepositoryAssertions.AssertSuccess(bResult);
            ShareLinkRepositoryAssertions.AssertPreconditionFailed(firstSave);
        }
        finally
        {
            bCommitted.TrySetResult();
        }

        await using var sql = await database.OpenConnectionAsync();
        var afterConflict = await data.ReadShareLinkAsync(sql, seeded.Id);
        var outboxAfterConflict = await data.ReadOutboxAsync(sql);
        Assert.Multiple(() =>
        {
            Assert.That(afterConflict.Status, Is.EqualTo("DISABLED"));
            Assert.That(afterConflict.Version, Is.EqualTo(4));
            Assert.That(afterConflict.Title, Is.EqualTo("Original title"));
            Assert.That(outboxAfterConflict.Select(row => row.EventType),
                Is.EqualTo(new[] { "ShareLinkDisabled" }));
        });

        var retry = await scopeA.Executor.ExecuteAsync(async ct =>
        {
            var read = await scopeA.ShareLinkReader.ReadAsync(database.MountId, seeded.PublicId, ct);
            if (read.IsFailed) return Result.Fail(read.Errors);
            if (read.Value is null) return Result.Fail("The link was not found.");
            var link = read.Value.Link;
            Assert.Multiple(() =>
            {
                Assert.That(link.Version, Is.EqualTo(4));
                Assert.That(link.Status, Is.EqualTo(ShareLinkStatus.Disabled));
            });
            var expectedVersion = link.Version;
            var changed = link.UpdatePolicy(link.Policy with { Title = newTitle }, t);
            if (changed.IsFailed) return changed;
            var registered = await scopeA.ShareLinks.UpdateAsync(link, expectedVersion, ct);
            if (registered.IsFailed) return registered;
            var saved = await scopeA.UnitOfWork.SaveChangesAsync(ct);
            return saved.IsSuccess ? Result.Ok() : Result.Fail(saved.Errors);
        });
        ShareLinkRepositoryAssertions.AssertSuccess(retry);

        var finalRow = await data.ReadShareLinkAsync(sql, seeded.Id);
        var outbox = await data.ReadOutboxAsync(sql);
        var (spacePublicId, mountPublicId) = await data.ReadLocationAsync(sql, database.MountId);
        Assert.Multiple(() =>
        {
            Assert.That(finalRow.Status, Is.EqualTo("DISABLED"));
            Assert.That(finalRow.Version, Is.EqualTo(5));
            Assert.That(finalRow.Title, Is.EqualTo(newTitle));
            Assert.That(outbox.Select(row => row.EventType),
                Is.EqualTo(new[] { "ShareLinkDisabled", "ShareLinkUpdated" }));
        });
        foreach (var row in outbox)
        {
            Assert.Multiple(() =>
            {
                Assert.That(ShareLinkRepositoryAssertions.PayloadGuid(row, "spacePublicId"),
                    Is.EqualTo(spacePublicId));
                Assert.That(ShareLinkRepositoryAssertions.PayloadGuid(row, "mountPublicId"),
                    Is.EqualTo(mountPublicId));
            });
        }
    }

    private async Task<ShareLinkReadSnapshot?> ReadOnceAsync(
        FolderRepositoryScope scope, NpgsqlCommandRecorder recorder, Guid publicId)
    {
        recorder.Clear();
        var result = await scope.ShareLinkReader.ReadAsync(database.MountId, publicId);
        Assert.Multiple(() =>
        {
            Assert.That(recorder.CommandCount, Is.EqualTo(1), result.ToString());
            Assert.That(recorder.Statements, Has.Count.EqualTo(1), result.ToString());
        });
        return ShareLinkRepositoryAssertions.RequireSuccess(result);
    }

    private async Task<Result> RunCompetingDisableAsync(
        FolderRepositoryScope scope,
        Guid publicId,
        Task aRead,
        TaskCompletionSource bCommitted,
        DateTimeOffset now)
    {
        try
        {
            await aRead.WaitAsync(FolderRepositoryTestDatabase.Timeout);
            return await scope.Executor.ExecuteAsync(async ct =>
            {
                var read = await scope.ShareLinkReader.ReadAsync(database.MountId, publicId, ct);
                if (read.IsFailed) return Result.Fail(read.Errors);
                if (read.Value is null) return Result.Fail("The link was not found.");
                var link = read.Value.Link;
                var expectedVersion = link.Version;
                var disabled = link.Disable(now);
                if (disabled.IsFailed) return disabled;
                var registered = await scope.ShareLinks.UpdateAsync(link, expectedVersion, ct);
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
}
