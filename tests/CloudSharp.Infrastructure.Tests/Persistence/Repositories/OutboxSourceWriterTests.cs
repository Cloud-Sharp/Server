using CloudSharp.Core.Abstractions.Persistence.Trash;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Tokens;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.Domain.ShareLinks;
using CloudSharp.Core.Domain.TrashOperations;
using Dapper;
using FluentResults;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;
using static CloudSharp.Infrastructure.Tests.Persistence.Repositories.FolderRepositoryAssertions;
using static CloudSharp.Infrastructure.Tests.Persistence.Repositories.FolderRepositoryTestDatabase;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories;

[TestFixture]
[Category("Integration")]
[NonParallelizable]
public sealed class OutboxSourceWriterTests
{
    private readonly FolderRepositoryTestDatabase database = new("cloudsharp_outbox_sources");

    [OneTimeSetUp]
    public Task StartAsync() => database.StartAsync();

    [SetUp]
    public Task ResetAsync() => database.ResetAsync();

    [OneTimeTearDown]
    public async Task StopAsync() => await database.DisposeAsync();

    [Test]
    public async Task Writers_ShouldRequireTransactionBeforeRegisteringChanges()
    {
        var folder = await database.InsertFolderAsync(database.MountId, null, "root");
        var file = await database.InsertFileAsync(database.MountId, null, "file.pdf");
        var link = CreateLink(folder);
        var target = new TrashOperationTarget(folder.Id, TrashOperationTargetType.Folder, folder.PublicId!.Value);
        var trash = RequireSuccess(TrashOperation.Create(SpaceId, database.MountId, UserId,
            TrashOperationType.Trash, target, TrashedAt));
        var analysis = RequireSuccess(FileAnalysis.Create(file.Id, SpaceId, database.MountId,
            FileAnalysisType.Metadata, 1, CreatedAt));
        await using var scope = database.CreateScope();
        Assert.ThrowsAsync<InvalidOperationException>(() => scope.ShareLinks.AddAsync(link));
        Assert.ThrowsAsync<InvalidOperationException>(() => scope.Trash.AddAsync(trash));
        Assert.ThrowsAsync<InvalidOperationException>(() => scope.AnalysisWriter.AddAsync(analysis));
        Assert.ThrowsAsync<InvalidOperationException>(() => scope.Revoker.RevokeForPurgedTargetsAsync([link.Target], PurgedAt));
        Assert.That(scope.Context.ChangeTracker.HasChanges(), Is.False);
        Assert.That(RequireSuccess(await scope.UnitOfWork.SaveChangesAsync()), Is.Zero);
        Assert.That(await scope.Context.OutboxEvents.CountAsync(), Is.Zero);
    }

    [Test]
    public async Task ShareLink_ShouldReserveIdAndCommitOnceWithoutOverwritingAccessStats()
    {
        var folder = await database.InsertFolderAsync(database.MountId, null, "shared");
        var link = CreateLink(folder);
        await using var scope = database.CreateScope();
        await using var observer = await database.OpenConnectionAsync();
        var id = RequireSuccess(await scope.Executor.ExecuteAsync(async ct =>
        {
            var assigned = RequireSuccess(await scope.ShareLinks.AddAsync(link, ct));
            Assert.That(assigned, Is.Positive);
            AssertSuccess(await scope.UnitOfWork.SaveChangesAsync(ct));
            AssertSuccess(await scope.UnitOfWork.SaveChangesAsync(ct));
            Assert.That(await observer.ExecuteScalarAsync<long>("SELECT count(*) FROM share_links"), Is.Zero);
            Assert.That(await observer.ExecuteScalarAsync<long>("SELECT count(*) FROM outbox_events"), Is.Zero);
            Assert.That(link.DomainEvents, Has.Count.EqualTo(1));
            return Result.Ok(assigned);
        }));

        Assert.That(link.DomainEvents, Is.Empty);
        var db = scope.Context;
        var row = await db.ShareLinks.AsNoTracking().SingleAsync();
        var created = await db.OutboxEvents.SingleAsync();
        var mount = await db.Mounts.Where(m => m.Id == database.MountId).Select(m => m.PublicId).SingleAsync();
        Assert.That(row.Id, Is.EqualTo(id));
        Assert.That(created.AggregateId, Is.EqualTo(id));
        Assert.That(created.AggregatePublicId, Is.EqualTo(link.PublicId));
        Assert.That(created.SpaceId, Is.EqualTo(SpaceId));
        Assert.That(created.PayloadJson, Does.Contain(mount.ToString()).And.Not.Contain("secret"));

        var change = row.ToDomain(default);
        var stale = row.ToDomain(default);
        AssertSuccess(change.Disable(UpdatedAt));
        await observer.ExecuteAsync("""
            UPDATE share_links SET download_attempt_count = 5, download_completed_count = 3, last_accessed_at = @at
            """, new { at = TrashedAt });
        var limited = row.ToDomain(default);
        AssertSuccess(limited.UpdatePolicy(limited.Policy with { MaxDownloadCount = 2 }, UpdatedAt));
        AssertErrorCode(await SaveAsync(scope, ct => scope.ShareLinks.UpdateAsync(limited, row.Version, ct)),
            ErrorCodes.ShareLink.DownloadLimitTooSmall);
        AssertSuccess(await SaveAsync(scope, ct => scope.ShareLinks.UpdateAsync(change, row.Version, ct)));
        AssertSuccess(stale.Revoke(UpdatedAt));
        AssertErrorCode(await SaveAsync(scope, ct => scope.ShareLinks.UpdateAsync(stale, row.Version, ct)),
            ErrorCodes.Common.PreconditionFailed);
        Assert.That(stale.DomainEvents, Has.Count.EqualTo(1));
        var saved = await db.ShareLinks.AsNoTracking().SingleAsync();
        Assert.That(saved.DownloadAttemptCount, Is.EqualTo(5));
        Assert.That(saved.DownloadCompletedCount, Is.EqualTo(3));
        Assert.That(saved.LastAccessedAt, Is.EqualTo(TrashedAt));
        Assert.That(saved.Status, Is.EqualTo(ShareLinkStatus.Disabled));
        Assert.That(saved.Version, Is.EqualTo(row.Version + 1));
        Assert.That(await EventTypesAsync(scope), Is.EqualTo(new[] { "ShareLinkCreated", "ShareLinkDisabled" }));
    }

    [Test]
    public async Task Purge_ShouldRevokeOnlyMatchingLinksOnceAndRollBackTogether()
    {
        var folder = await database.InsertFolderAsync(database.MountId, null, "purge");
        var link = CreateLink(folder);
        var other = CreateLink(await database.InsertFolderAsync(database.MountId, null, "keep"));
        await using var scope = database.CreateScope();
        AssertSuccess(await SaveAsync(scope, async ct =>
        {
            RequireSuccess(await scope.ShareLinks.AddAsync(link, ct));
            RequireSuccess(await scope.ShareLinks.AddAsync(other, ct));
            return Result.Ok();
        }));

        Task<Result> Revoke(CancellationToken ct) =>
            scope.Revoker.RevokeForPurgedTargetsAsync([link.Target, link.Target], PurgedAt, ct);
        var rollback = await scope.Executor.ExecuteAsync(async ct =>
        {
            AssertSuccess(await Revoke(ct));
            AssertSuccess(await scope.UnitOfWork.SaveChangesAsync(ct));
            return Result.Fail("abort purge");
        });
        Assert.That(rollback.IsFailed, Is.True);
        Assert.That(await scope.Context.ShareLinks.CountAsync(x => x.Status == ShareLinkStatus.Active), Is.EqualTo(2));
        Assert.That(await scope.Context.OutboxEvents.CountAsync(), Is.EqualTo(2));

        AssertSuccess(await SaveAsync(scope, async ct =>
        {
            AssertSuccess(await Revoke(ct));
            return await Revoke(ct);
        }));
        AssertSuccess(await SaveAsync(scope, Revoke));
        var revoked = await scope.Context.ShareLinks.SingleAsync(x => x.Status == ShareLinkStatus.Revoked);
        Assert.That(revoked.PublicId, Is.EqualTo(link.PublicId));
        Assert.That(revoked.RevokedAt, Is.EqualTo(PurgedAt));
        var message = await scope.Context.OutboxEvents.SingleAsync(x => x.EventType == "ShareLinkRevoked");
        Assert.That(message.AggregateId, Is.EqualTo(revoked.Id));
        Assert.That(message.PayloadJson, Does.Contain("TARGET_PURGED"));
    }

    private ShareLink CreateLink(SeededEntry folder) =>
        RequireSuccess(ShareLink.Create(SpaceId, database.MountId, UserId,
            TokenHash.Reconstitute($"secret-{folder.Id}"), ShareLinkTarget.Folder(SpaceId, database.MountId, folder.Id),
            new ShareLinkPolicy(Title: "secret-title"), null, CreatedAt));

    [Test]
    public async Task Trash_ShouldLinkRootAndRequestInOneSave()
    {
        var root = await database.InsertFolderAsync(database.MountId, null, "trash", updatedAt: CreatedAt);
        var target = new TrashOperationTarget(root.Id, TrashOperationTargetType.Folder, root.PublicId!.Value);
        var operation = RequireSuccess(TrashOperation.Create(SpaceId, database.MountId, UserId,
            TrashOperationType.Trash, target, TrashedAt));
        await using var scope = database.CreateScope();
        AssertSuccess(await SaveAsync(scope, async ct =>
        {
            var folder = RequireSuccess(await scope.Folders.ReadAsync(database.MountId, target.PublicId, ct))!.Folder;
            var version = folder.Version;
            var id = RequireSuccess(await scope.Trash.AddAsync(operation, ct));
            AssertSuccess(folder.BeginTrash(id, TrashedAt));
            return await scope.Writer.UpdateAsync(folder, version, ct);
        }));

        var row = await scope.Context.TrashOperations.SingleAsync();
        var entry = await scope.Context.DirectoryEntries.SingleAsync();
        Assert.That(entry.TrashOperationId, Is.EqualTo(row.Id));
        Assert.That(row.FolderId, Is.EqualTo(entry.Id));
        var request = await scope.Context.OutboxEvents.SingleAsync(x => x.EventType == "TrashOperationRequested");
        Assert.That(request.AggregateId, Is.EqualTo(row.Id));
    }

    [Test]
    public async Task Trash_ShouldCaptureOnlyAcceptedProgressAndCommitPurgeOnce()
    {
        var folder = await database.InsertFolderAsync(database.MountId, null, "root");
        var target = new TrashOperationTarget(folder.Id, TrashOperationTargetType.Folder, folder.PublicId!.Value);
        var operation = RequireSuccess(TrashOperation.Create(SpaceId, database.MountId, UserId,
            TrashOperationType.Purge, target, CreatedAt));
        await using var scope = database.CreateScope();
        long id = 0;
        AssertSuccess(await SaveAsync(scope, async ct =>
        {
            id = RequireSuccess(await scope.Trash.AddAsync(operation, ct));
            return Result.Ok();
        }));
        var db = scope.Context;
        Assert.That((await db.OutboxEvents.SingleAsync()).AggregateId, Is.EqualTo(id));
        async Task<TrashOperation> ReadAsync() =>
            (await db.TrashOperations.AsNoTracking().SingleAsync()).ToDomain(target.PublicId, default, null);
        var current = await ReadAsync();
        var pending = TrashOperationSnapshot.FromDomain(current);
        var lease = CreatedAt.AddMinutes(10);
        AssertSuccess(current.Start("worker", lease, CreatedAt));
        AssertSuccess(await SaveTrashAsync(scope, current, pending));

        var beforeProgress = TrashOperationSnapshot.FromDomain(current);
        var stale = beforeProgress.ToDomain();
        AssertSuccess(current.Advance("worker", "opaque/page-2", 4, lease, CreatedAt.AddSeconds(1)));
        AssertSuccess(await SaveTrashAsync(scope, current, beforeProgress));
        AssertSuccess(stale.Complete("worker", 1, CreatedAt.AddSeconds(2)));
        AssertSuccess(await SaveTrashAsync(scope, stale, beforeProgress, expected: false));
        Assert.That(stale.DomainEvents, Has.Count.EqualTo(1));
        Assert.That(await EventTypesAsync(scope), Is.EqualTo(new[] { "TrashOperationRequested" }));

        var advanced = await ReadAsync();
        Assert.That(advanced.Cursor, Is.EqualTo("opaque/page-2"));
        Assert.That(advanced.ProcessedCount, Is.EqualTo(4));
        var observed = TrashOperationSnapshot.FromDomain(advanced);
        AssertSuccess(advanced.Complete("worker", 5, CreatedAt.AddSeconds(3)));
        var rollback = await scope.Executor.ExecuteAsync(async ct =>
        {
            Assert.That(RequireSuccess(await scope.Trash.TryUpdateAsync(advanced, observed, ct)), Is.True);
            AssertSuccess(await scope.UnitOfWork.SaveChangesAsync(ct));
            return Result.Fail("abort after save");
        });
        Assert.That(rollback.IsFailed, Is.True);
        Assert.That((await ReadAsync()).Status, Is.EqualTo(TrashOperationStatus.Processing));
        Assert.That(advanced.DomainEvents, Has.Count.EqualTo(1));

        AssertSuccess(await SaveTrashAsync(scope, advanced, observed));
        Assert.That(advanced.DomainEvents, Is.Empty);
        Assert.That((await ReadAsync()).Status, Is.EqualTo(TrashOperationStatus.Completed));
        Assert.That(await EventTypesAsync(scope), Is.EqualTo(new[] { "TrashOperationRequested", "TreePurged" }));
        var purged = await db.OutboxEvents.SingleAsync(x => x.EventType == "TreePurged");
        var requester = await db.Users.Where(u => u.Id == UserId).Select(u => u.PublicId).SingleAsync();
        Assert.That(purged.PayloadJson, Does.Contain(requester.ToString()).And.Not.Contain("opaque"));
    }

    [Test]
    public async Task Trash_ShouldRejectDuplicateActiveRequestsAndConflictingRetries()
    {
        var file = await database.InsertFileAsync(database.MountId, null, "entry");
        var target = new TrashOperationTarget(file.Id, TrashOperationTargetType.File, file.PublicId!.Value);
        await using var scope = database.CreateScope();
        Task<Result<int>> RequestAsync() => SaveAsync(scope, async ct =>
        {
            var request = RequireSuccess(TrashOperation.Create(SpaceId, database.MountId, UserId,
                TrashOperationType.Trash, target, CreatedAt));
            RequireSuccess(await scope.Trash.AddAsync(request, ct));
            return Result.Ok();
        });

        AssertSuccess(await RequestAsync());
        AssertErrorCode(await RequestAsync(), ErrorCodes.Trash.OperationConflict);
        var current = (await scope.Context.TrashOperations.AsNoTracking().SingleAsync())
            .ToDomain(target.PublicId, default, null);
        var pending = TrashOperationSnapshot.FromDomain(current);
        AssertSuccess(current.Start("worker", CreatedAt.AddMinutes(1), CreatedAt));
        AssertSuccess(await SaveTrashAsync(scope, current, pending));
        var processing = TrashOperationSnapshot.FromDomain(current);
        AssertSuccess(current.Fail("worker", "TRASH_FAILED", CreatedAt.AddSeconds(1)));
        AssertSuccess(await SaveTrashAsync(scope, current, processing));

        AssertSuccess(await RequestAsync());
        var failed = TrashOperationSnapshot.FromDomain(current);
        AssertSuccess(current.Retry(CreatedAt.AddSeconds(2)));
        var conflict = await scope.Executor.ExecuteAsync(ct => scope.Trash.TryUpdateAsync(current, failed, ct));
        AssertErrorCode(conflict, ErrorCodes.Trash.OperationConflict);
        Assert.That(current.DomainEvents, Has.Count.EqualTo(1));
        Assert.That((await scope.Context.TrashOperations.SingleAsync(x => x.Id == current.Id)).Status,
            Is.EqualTo(TrashOperationStatus.Failed));
        Assert.That(await EventTypesAsync(scope),
            Is.EqualTo(new[] { "TrashOperationRequested", "TrashOperationFailed", "TrashOperationRequested" }));
    }

    private static Task<Result<int>> SaveTrashAsync(FolderRepositoryScope scope, TrashOperation operation,
        TrashOperationSnapshot observed, bool expected = true) =>
        SaveAsync(scope, async ct =>
        {
            Assert.That(RequireSuccess(await scope.Trash.TryUpdateAsync(operation, observed, ct)), Is.EqualTo(expected));
            return Result.Ok();
        });

    [Test]
    public async Task Analysis_ShouldGuardExecutionStatusAndJobAndPublishOutcomeWithScheduledRetry()
    {
        var file = await database.InsertFileAsync(database.MountId, null, "sample.pdf");
        var due = CreatedAt.AddMinutes(1);
        FileAnalysis Plan() => RequireSuccess(FileAnalysis.Create(file.Id, SpaceId, database.MountId,
            FileAnalysisType.Metadata, 1, CreatedAt, availableAt: due));
        var analysis = Plan();
        await using var scope = database.CreateScope();
        var db = scope.Context;
        AssertSuccess(await SaveAsync(scope, ct => scope.AnalysisWriter.AddAsync(analysis, ct)));
        AssertErrorCode(await SaveAsync(scope, ct => scope.AnalysisWriter.AddAsync(Plan(), ct)),
            ErrorCodes.FileAnalysis.InvalidState);
        var planned = await db.OutboxEvents.SingleAsync();
        Assert.That(planned.AvailableAt, Is.EqualTo(due));
        Assert.That(planned.AggregatePublicId, Is.EqualTo(analysis.PublicId));
        Assert.That(planned.SpaceId, Is.EqualTo(SpaceId));

        var pending = (await db.FileAnalyses.AsNoTracking().SingleAsync()).ToDomain(SpaceId, default, Guid.Empty);
        var jobId = Guid.NewGuid();
        AssertSuccess(pending.Start(jobId, due));
        AssertSuccess(await SaveAsync(scope, ct =>
            scope.AnalysisWriter.UpdateAsync(pending, FileAnalysisStatus.Pending, null, ct)));
        var processing = (await db.FileAnalyses.AsNoTracking().SingleAsync()).ToDomain(SpaceId, default, Guid.Empty);
        var finished = due.AddSeconds(1);
        AssertSuccess(processing.Fail("ANALYSIS_PROVIDER_FAILED", finished));

        foreach (var (status, job) in new (FileAnalysisStatus, Guid?)[]
        {
            (FileAnalysisStatus.Pending, jobId),
            (FileAnalysisStatus.Processing, null),
            (FileAnalysisStatus.Processing, Guid.NewGuid())
        })
        {
            AssertErrorCode(await SaveAsync(scope, ct => scope.AnalysisWriter.UpdateAsync(processing, status, job, ct)),
                ErrorCodes.Common.PreconditionFailed);
        }
        Assert.That(await db.OutboxEvents.CountAsync(), Is.EqualTo(1));
        Assert.That(processing.DomainEvents, Has.Count.EqualTo(1));
        var retryDue = finished.AddMinutes(2);
        var retry = RequireSuccess(processing.ScheduleRetry(finished, retryDue));
        AssertSuccess(await SaveAsync(scope, async ct =>
        {
            AssertSuccess(await scope.AnalysisWriter.UpdateAsync(processing, FileAnalysisStatus.Processing, jobId, ct));
            AssertSuccess(await scope.AnalysisWriter.AddAsync(retry, ct));
            AssertSuccess(await scope.UnitOfWork.SaveChangesAsync(ct));
            return Result.Ok();
        }));

        var attempts = await db.FileAnalyses.OrderBy(x => x.ExecutionSequence).ToArrayAsync();
        Assert.That(attempts.Select(x => x.Status), Is.EqualTo(new[] { FileAnalysisStatus.Failed, FileAnalysisStatus.Pending }));
        Assert.That(attempts[1].Attempt, Is.EqualTo(attempts[0].Attempt));
        var events = await db.OutboxEvents.OrderBy(x => x.Id).ToArrayAsync();
        Assert.That(events.Select(x => x.EventType),
            Is.EqualTo(new[] { "FileAnalysisPlanned", "FileAnalysisFailed", "FileAnalysisPlanned" }));
        Assert.That(events[1].AggregateId, Is.EqualTo(processing.Id));
        Assert.That(events[1].PayloadJson, Does.Contain(file.PublicId!.Value.ToString()));
        Assert.That(events[2].AvailableAt, Is.EqualTo(retryDue));
        Assert.That(events[2].AggregatePublicId, Is.EqualTo(retry.PublicId));
    }

    [Test]
    [Property("CaseId", "OB-FA-03")]
    public async Task Analysis_ShouldRejectDuplicateSequenceAcrossSchemaVersions()
    {
        var file = await database.InsertFileAsync(database.MountId, null, "sample.pdf");
        // 도메인은 아직 버전 1만 만들 수 있으므로 다른 버전의 실행은 행으로 직접 넣는다.
        var stored = await database.InsertFileAnalysisAsync(
            file.Id, FileAnalysisType.Metadata, schemaVersion: 2, executionSequence: 3);
        await using var scope = database.CreateScope();
        Task<Result<int>> AddAsync(int sequence) => SaveAsync(scope, ct => scope.AnalysisWriter.AddAsync(
            RequireSuccess(FileAnalysis.Create(
                file.Id, SpaceId, database.MountId, FileAnalysisType.Metadata, 1, CreatedAt, sequence)), ct));

        AssertErrorCode(await AddAsync(3), ErrorCodes.FileAnalysis.InvalidState);

        Assert.That(await scope.Context.FileAnalyses.Select(x => x.Id).ToArrayAsync(), Is.EqualTo(new[] { stored }));
        Assert.That(await scope.Context.OutboxEvents.CountAsync(), Is.Zero);

        AssertSuccess(await AddAsync(4));
        Assert.That(await scope.Context.FileAnalyses.CountAsync(), Is.EqualTo(2));
        Assert.That(await EventTypesAsync(scope), Is.EqualTo(new[] { "FileAnalysisPlanned" }));
    }

    private static Task<Result<int>> SaveAsync(FolderRepositoryScope scope, Func<CancellationToken, Task<Result>> write) =>
        scope.Executor.ExecuteAsync(async ct =>
        {
            var result = await write(ct);
            return result.IsFailed ? Result.Fail<int>(result.Errors) : await scope.UnitOfWork.SaveChangesAsync(ct);
        });

    private static Task<string[]> EventTypesAsync(FolderRepositoryScope scope) =>
        scope.Context.OutboxEvents.OrderBy(x => x.Id).Select(x => x.EventType).ToArrayAsync();
}
