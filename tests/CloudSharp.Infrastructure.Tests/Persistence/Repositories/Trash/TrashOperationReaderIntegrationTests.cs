using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.Domain.TrashOperations;
using CloudSharp.Core.UseCases.Contents.Dtos;
using CloudSharp.Core.UseCases.Trash;
using CloudSharp.Infrastructure.Persistence.Repositories;
using Dapper;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;
using static CloudSharp.Infrastructure.Tests.Persistence.Repositories.FolderRepositoryAssertions;
using static CloudSharp.Infrastructure.Tests.Persistence.Repositories.FolderRepositoryTestDatabase;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Trash;

/// <summary>RP-69~71 ITrashOperationReader의 PostgreSQL 계약이다.</summary>
[TestFixture]
[Category("Integration")]
[NonParallelizable]
public sealed class TrashOperationReaderIntegrationTests
{
    private readonly FolderRepositoryTestDatabase database = new("cloudsharp_trash_operation_reader");
    private TrashRepositoryTestData data = null!;

    [OneTimeSetUp]
    public async Task StartAsync()
    {
        await database.StartAsync();
        data = new TrashRepositoryTestData(database);
    }

    [SetUp]
    public Task ResetAsync() => database.ResetAsync();

    [OneTimeTearDown]
    public async Task StopAsync() => await database.DisposeAsync();

    [Test]
    [Property("CaseId", "RP-69-DB-01")]
    public async Task ReadAsync_ShouldRestoreStateTargetAndEventReferences()
    {
        var folder = await database.InsertFolderAsync(database.MountId, null, "root");
        var stored = await data.InsertOperationAsync(TrashOperationType.Purge, folder,
            TrashOperationStatus.Processing, cursorJson: "\"opaque position\"");
        var automatic = await data.InsertOperationAsync(TrashOperationType.Trash, folder, requestedByUserId: null);
        await using var sql = await database.OpenConnectionAsync();
        var ids = await sql.QuerySingleAsync<(Guid Space, Guid Mount, Guid User)>("""
            SELECT s.public_id, m.public_id, u.public_id FROM mounts m
            JOIN spaces s ON s.id = m.space_id CROSS JOIN users u WHERE m.id = @MountId AND u.id = @UserId
            """, new { database.MountId, UserId });
        await using var scope = database.CreateScope();

        var operation = RequireSuccess(await scope.TrashReader.ReadAsync(stored.PublicId))!;
        var unattended = RequireSuccess(await scope.TrashReader.ReadAsync(automatic.PublicId))!;
        var missing = RequireSuccess(await scope.TrashReader.ReadAsync(Guid.CreateVersion7()));

        Assert.Multiple(() =>
        {
            Assert.That(operation.Id, Is.EqualTo(stored.Id));
            Assert.That(operation.Target, Is.EqualTo(new TrashTarget(ContentEntryType.Folder, folder.PublicId!.Value)));
            Assert.That(operation.TargetEntryId, Is.EqualTo(folder.Id));
            Assert.That(operation.Status, Is.EqualTo(TrashOperationStatus.Processing));
            Assert.That(operation.WorkerId, Is.EqualTo("trash-worker"));
            Assert.That(operation.LeaseExpiresAt, Is.EqualTo(UpdatedAt.AddMinutes(1)));
            Assert.That(operation.Cursor, Is.EqualTo("opaque position"));
            Assert.That(operation.Location.SpacePublicId, Is.EqualTo(ids.Space));
            Assert.That(operation.Location.MountPublicId, Is.EqualTo(ids.Mount));
            Assert.That(operation.RequesterPublicId, Is.EqualTo(ids.User));
            Assert.That(unattended.RequestedByUserId, Is.Null);
            Assert.That(unattended.RequesterPublicId, Is.Null);
            Assert.That(missing, Is.Null);
            Assert.That(scope.Context.ChangeTracker.Entries(), Is.Empty);
        });
    }

    [TestCase(TrashOperationStatus.Pending)]
    [TestCase(TrashOperationStatus.Processing)]
    [TestCase(TrashOperationStatus.Failed)]
    [Property("CaseId", "RP-70-DB-01")]
    public async Task HasEarlierUnfinishedDescendantAsync_ShouldFindAnEarlierUnfinishedOperationAtAnyDepth(
        TrashOperationStatus status)
    {
        var root = await database.InsertFolderAsync(database.MountId, null, "root");
        var middle = await database.InsertFolderAsync(database.MountId, root.Id, "middle");
        var deepest = await database.InsertFolderAsync(database.MountId, middle.Id, "deepest");
        var file = await database.InsertFileAsync(database.MountId, deepest.Id, "deep.txt");
        await data.InsertOperationAsync(TrashOperationType.Trash, file, status);
        var operation = await data.InsertOperationAsync(TrashOperationType.Trash, root);

        Assert.That(await HasEarlierAsync(operation), Is.True);
    }

    [Test]
    [Property("CaseId", "RP-70-DB-02")]
    public async Task HasEarlierUnfinishedDescendantAsync_ShouldIgnoreOperationsThatCannotOverlap()
    {
        var root = await database.InsertFolderAsync(database.MountId, null, "root");
        var child = await database.InsertFolderAsync(database.MountId, root.Id, "child");
        var file = await database.InsertFileAsync(database.MountId, child.Id, "file.txt");
        var sibling = await database.InsertFolderAsync(database.MountId, null, "sibling");
        var other = await database.InsertFolderAsync(database.OtherMountId, null, "other mount");
        await data.InsertOperationAsync(TrashOperationType.Trash, child, TrashOperationStatus.Completed);
        await data.InsertOperationAsync(TrashOperationType.Trash, sibling);
        await data.InsertOperationAsync(TrashOperationType.Trash, other);
        await data.InsertOperationAsync(TrashOperationType.Restore, root, TrashOperationStatus.Failed);
        var rootOperation = await data.InsertOperationAsync(TrashOperationType.Trash, root);
        var fileOperation = await data.InsertOperationAsync(TrashOperationType.Trash, file);

        Assert.That(await HasEarlierAsync(rootOperation), Is.False, "Finished, sibling, own and later operations do not block.");
        Assert.That(await HasEarlierAsync(fileOperation), Is.False, "A file has no descendants.");
    }

    [Test]
    [Property("CaseId", "RP-71-DB-01")]
    public async Task ReadWaitingOnAsync_ShouldReturnOnlyLaterPendingOperationsThatContainTheRoot()
    {
        var top = await database.InsertFolderAsync(database.MountId, null, "top");
        var middle = await database.InsertFolderAsync(database.MountId, top.Id, "middle");
        var root = await database.InsertFolderAsync(database.MountId, middle.Id, "root");
        var child = await database.InsertFolderAsync(database.MountId, root.Id, "child");
        var sibling = await database.InsertFolderAsync(database.MountId, top.Id, "sibling");
        await data.InsertOperationAsync(TrashOperationType.Restore, top);
        var finishing = await data.InsertOperationAsync(TrashOperationType.Trash, root, TrashOperationStatus.Processing);
        var first = await data.InsertOperationAsync(TrashOperationType.Trash, middle);
        var second = await data.InsertOperationAsync(TrashOperationType.Trash, top);
        await data.InsertOperationAsync(TrashOperationType.Purge, top, TrashOperationStatus.Failed);
        await data.InsertOperationAsync(TrashOperationType.Trash, child);
        await data.InsertOperationAsync(TrashOperationType.Trash, sibling);
        await using var scope = database.CreateScope();
        var operation = RequireSuccess(await scope.TrashReader.ReadAsync(finishing.PublicId))!;

        Assert.Throws<InvalidOperationException>(() => scope.TrashReader.ReadWaitingOnAsync(operation));
        await using var transaction = await scope.Context.Database.BeginTransactionAsync();
        var waiting = RequireSuccess(await scope.TrashReader.ReadWaitingOnAsync(operation));

        Assert.That(waiting.Select(item => item.PublicId), Is.EqualTo(new[] { first.PublicId, second.PublicId }));
        Assert.That(waiting.Select(item => item.Target.PublicId),
            Is.EqualTo(new[] { middle.PublicId!.Value, top.PublicId!.Value }));
        await using var observer = await database.OpenConnectionAsync();
        var unlocked = await observer.QueryAsync<long>(
            "SELECT id FROM trash_operations WHERE id = ANY(@Ids) FOR NO KEY UPDATE SKIP LOCKED",
            new { Ids = new[] { first.Id, second.Id, finishing.Id } });
        Assert.That(unlocked, Is.EqualTo(new[] { finishing.Id }));
    }

    private async Task<bool> HasEarlierAsync(SeededOperation seeded)
    {
        await using var scope = database.CreateScope();
        var operation = RequireSuccess(await scope.TrashReader.ReadAsync(seeded.PublicId))!;
        return RequireSuccess(await scope.TrashReader.HasEarlierUnfinishedDescendantAsync(operation));
    }

    [Test]
    [Explicit("Pending trash repository implementation.")]
    [Category("TrashRepositoryPendingContract")]
    [Property("CaseId", "RP-73-DB-01")]
    public async Task ReadAsync_ShouldRestoreSpaceScopedSnapshotWithoutTracking()
    {
        var file = await database.InsertFileAsync(database.MountId, null, "report.txt", sizeBytes: 64);
        var startedAt = FolderRepositoryTestDatabase.UpdatedAt.AddMinutes(-20);
        var leaseExpiresAt = FolderRepositoryTestDatabase.UpdatedAt.AddMinutes(10);
        var operation = await data.InsertOperationAsync(
            TrashOperationType.Trash,
            file,
            TrashOperationStatus.Processing,
            cursorJson: "\"position-7\"",
            attempt: 3,
            processedCount: 7,
            workerId: "worker-7",
            leaseExpiresAt: leaseExpiresAt,
            createdAt: FolderRepositoryTestDatabase.TrashedAt,
            updatedAt: FolderRepositoryTestDatabase.UpdatedAt,
            startedAt: startedAt);
        var row = await data.ReadOperationAsync(operation.Id);
        await using var scope = database.CreateScope();

        var first = RequireSuccess(await scope.TrashReader.ReadAsync(SpaceId, operation.PublicId));
        var second = RequireSuccess(await scope.TrashReader.ReadAsync(SpaceId, operation.PublicId));

        Assert.That(first, Is.Not.Null);
        Assert.That(second, Is.Not.Null);
        TrashRepositoryAssertions.AssertOperationMatchesRow(first!, row);
        TrashRepositoryAssertions.AssertOperationMatchesRow(second!, row);
        Assert.Multiple(() =>
        {
            Assert.That(second, Is.Not.SameAs(first));
            Assert.That(scope.Context.ChangeTracker.Entries(), Is.Empty);
        });
    }

    [Test]
    [Explicit("Pending trash repository implementation.")]
    [Category("TrashRepositoryPendingContract")]
    [Property("CaseId", "RP-73-DB-02")]
    public async Task ReadAsync_ShouldRestoreRequesterlessOperationInArchivedMount()
    {
        var folder = await database.InsertFolderAsync(
            database.MountId, null, "archived-root", status: ContentLifecycleStatus.Trashed);
        await data.SetMountStatusAsync(database.MountId, MountStatus.Archived, FolderRepositoryTestDatabase.UpdatedAt);
        var operation = await data.InsertOperationAsync(
            TrashOperationType.Purge, folder, TrashOperationStatus.Pending, requestedByUserId: null);
        var row = await data.ReadOperationAsync(operation.Id);
        await using var scope = database.CreateScope();

        var snapshot = RequireSuccess(await scope.TrashReader.ReadAsync(SpaceId, operation.PublicId));

        Assert.That(snapshot, Is.Not.Null);
        TrashRepositoryAssertions.AssertOperationMatchesRow(snapshot!, row);
        Assert.Multiple(() =>
        {
            Assert.That(snapshot!.Target.Type, Is.EqualTo(ContentEntryType.Folder));
            Assert.That(snapshot.TargetEntryId, Is.EqualTo(folder.Id));
            Assert.That(snapshot.Target.PublicId, Is.EqualTo(folder.PublicId));
            Assert.That(snapshot.Location.SpacePublicId, Is.EqualTo(row.SpacePublicId));
            Assert.That(snapshot.Location.MountPublicId, Is.EqualTo(row.MountPublicId));
            Assert.That(snapshot.RequestedByUserId, Is.Null);
            Assert.That(snapshot.RequesterPublicId, Is.Null);
        });
    }

    [Test]
    [Explicit("Pending trash repository implementation.")]
    [Category("TrashRepositoryPendingContract")]
    [Property("CaseId", "RP-73-DB-03")]
    public async Task ReadAsync_ShouldHideOperationFromOtherSpaceAndReturnNullWhenMissing()
    {
        var folder = await database.InsertFolderAsync(database.MountId, null, "root");
        var operation = await data.InsertOperationAsync(TrashOperationType.Trash, folder);
        await using var scope = database.CreateScope();

        var otherSpace = RequireSuccess(await scope.TrashReader.ReadAsync(OtherSpaceId, operation.PublicId));
        var missing = RequireSuccess(await scope.TrashReader.ReadAsync(SpaceId, Guid.CreateVersion7()));

        Assert.Multiple(() =>
        {
            Assert.That(otherSpace, Is.Null);
            Assert.That(missing, Is.Null);
        });
    }

    private static IEnumerable<TestCaseData> UnfinishedOperationCases()
    {
        foreach (var type in Enum.GetValues<TrashOperationType>())
        {
            foreach (var folder in new[] { false, true })
            {
                foreach (var status in Enum.GetValues<TrashOperationStatus>())
                {
                    if (status == TrashOperationStatus.Failed)
                    {
                        yield return new TestCaseData(type, status, folder, ErrorCodes.Trash.StorageDeleteFailed)
                            .SetName($"FindUnfinishedAsync_ShouldFindUnfinished_{(folder ? "Folder" : "File")}_{type}_{status}_RetryWaiting");
                        yield return new TestCaseData(type, status, folder, ErrorCodes.Trash.RetryExhausted)
                            .SetName($"FindUnfinishedAsync_ShouldFindUnfinished_{(folder ? "Folder" : "File")}_{type}_{status}_Exhausted");
                    }
                    else
                    {
                        yield return new TestCaseData(type, status, folder, null)
                            .SetName($"FindUnfinishedAsync_ShouldFindUnfinished_{(folder ? "Folder" : "File")}_{type}_{status}");
                    }
                }
            }
        }
    }

    [TestCaseSource(nameof(UnfinishedOperationCases))]
    [Explicit("Pending trash repository implementation.")]
    [Category("TrashRepositoryPendingContract")]
    [Property("CaseId", "RP-74-DB-01")]
    public async Task FindUnfinishedAsync_ShouldReturnUnfinishedOperationIgnoringCompletedHistory(
        TrashOperationType type,
        TrashOperationStatus status,
        bool folder,
        string? lastErrorCode)
    {
        SeededEntry target = folder
            ? await database.InsertFolderAsync(database.MountId, null, "target")
            : await database.InsertFileAsync(database.MountId, null, "target.txt");
        await data.InsertOperationAsync(type, target, TrashOperationStatus.Completed);
        var unfinished = await data.InsertOperationAsync(
            type, target, status, lastErrorCode: lastErrorCode);
        var before = await data.ReadOperationAsync(unfinished.Id);
        await using var independent = await database.OpenConnectionAsync();
        var eventsBefore = await independent.ExecuteScalarAsync<int>("SELECT COUNT(*)::int FROM outbox_events");
        await using var scope = database.CreateScope();
        await using var holder = await FolderRepositoryLocking.HoldAsync(
            scope, database.MountId, ContentTreeLockMode.Exclusive);

        var result = await scope.TrashReader.FindUnfinishedAsync(database.MountId, target.Id, type);

        var found = RequireSuccess(result);
        Assert.That(found, Is.Not.Null);
        TrashRepositoryAssertions.AssertOperationMatchesRow(found!, before);
        var after = await data.ReadOperationAsync(unfinished.Id);
        var eventsAfter = await independent.ExecuteScalarAsync<int>("SELECT COUNT(*)::int FROM outbox_events");
        Assert.Multiple(() =>
        {
            Assert.That(after, Is.EqualTo(before));
            Assert.That(eventsAfter, Is.EqualTo(eventsBefore));
        });
    }

    [Test]
    [Explicit("Pending trash repository implementation.")]
    [Category("TrashRepositoryPendingContract")]
    [Property("CaseId", "RP-74-DB-02")]
    public async Task FindUnfinishedAsync_ShouldReturnPendingRestoreTargetingRestoringFile()
    {
        var file = await database.InsertFileAsync(database.MountId, null, "doc.txt");
        var originalTrash = await data.InsertOperationAsync(
            TrashOperationType.Trash, file, TrashOperationStatus.Completed);
        await data.SetStateAsync(ContentLifecycleStatus.Restoring, originalTrash, file);
        var restore = await data.InsertOperationAsync(TrashOperationType.Restore, file, TrashOperationStatus.Pending);
        var row = await data.ReadOperationAsync(restore.Id);
        await using var scope = database.CreateScope();
        await using var holder = await FolderRepositoryLocking.HoldAsync(
            scope, database.MountId, ContentTreeLockMode.Exclusive);

        var result = await scope.TrashReader.FindUnfinishedAsync(database.MountId, file.Id, TrashOperationType.Restore);

        var found = RequireSuccess(result);
        Assert.That(found, Is.Not.Null);
        TrashRepositoryAssertions.AssertOperationMatchesRow(found!, row);
        Assert.Multiple(() =>
        {
            Assert.That(found!.Id, Is.EqualTo(restore.Id));
            Assert.That(found.PublicId, Is.EqualTo(restore.PublicId));
        });
    }

    [Test]
    [Explicit("Pending trash repository implementation.")]
    [Category("TrashRepositoryPendingContract")]
    [Property("CaseId", "RP-74-DB-03")]
    public async Task FindUnfinishedAsync_ShouldNotUseOtherTypeTargetOrMountRows()
    {
        var file = await database.InsertFileAsync(database.MountId, null, "doc.txt");
        var otherFile = await database.InsertFileAsync(database.MountId, null, "other.txt");
        await data.InsertOperationAsync(TrashOperationType.Trash, file, TrashOperationStatus.Completed);
        await data.InsertOperationAsync(TrashOperationType.Restore, file, TrashOperationStatus.Processing);
        await data.InsertOperationAsync(TrashOperationType.Trash, otherFile, TrashOperationStatus.Pending);
        await using var scope = database.CreateScope();
        await using var holder = await FolderRepositoryLocking.HoldAsync(
            scope, database.MountId, ContentTreeLockMode.Exclusive);

        var completedTrash = RequireSuccess(
            await scope.TrashReader.FindUnfinishedAsync(database.MountId, file.Id, TrashOperationType.Trash));
        var otherMountRestore = RequireSuccess(
            await scope.TrashReader.FindUnfinishedAsync(database.OtherMountId, file.Id, TrashOperationType.Restore));

        Assert.Multiple(() =>
        {
            Assert.That(completedTrash, Is.Null);
            Assert.That(otherMountRestore, Is.Null);
        });
    }

    [TestCase(true)]
    [TestCase(false)]
    [Explicit("Pending trash repository implementation.")]
    [Category("TrashRepositoryPendingContract")]
    [Property("CaseId", "RP-74-DB-04")]
    public async Task FindUnfinishedAsync_ShouldObserveRegistrationOnlyAfterMountLockHolderCommits(bool commit)
    {
        var folder = await database.InsertFolderAsync(database.MountId, null, "root");
        var created = RequireSuccess(TrashOperation.Create(
            SpaceId,
            database.MountId,
            UserId,
            TrashOperationType.Trash,
            new TrashOperationTarget(folder.Id, TrashOperationTargetType.Folder, folder.PublicId!.Value),
            FolderRepositoryTestDatabase.UpdatedAt));
        await using var ownerScope = database.CreateScope();
        await using var holder = await FolderRepositoryLocking.HoldAsync(
            ownerScope, database.MountId, ContentTreeLockMode.Exclusive);
        var added = await ownerScope.Trash.AddAsync(created);
        AssertSuccess(added);
        AssertSuccess(await ownerScope.UnitOfWork.SaveChangesAsync());

        await using var waiterScope = database.CreateScope();
        await using var waiter = await FolderRepositoryLocking.StartWaiterAsync(
            waiterScope, database.MountId, ContentTreeLockMode.Exclusive);
        await using var observer = await database.OpenConnectionAsync();
        await FolderRepositoryLocking.WaitUntilBlockedByAsync(observer, waiter, holder.BackendPid);

        if (commit)
        {
            await holder.CommitAsync();
        }
        else
        {
            await holder.RollbackAsync();
        }

        var acquired = RequireSuccess(await waiter.Call.WaitAsync(FolderRepositoryTestDatabase.Timeout));
        Assert.That(acquired, Is.Not.Null);
        var found = RequireSuccess(
            await waiterScope.TrashReader.FindUnfinishedAsync(database.MountId, folder.Id, TrashOperationType.Trash));

        if (commit)
        {
            Assert.That(found, Is.Not.Null);
            Assert.Multiple(() =>
            {
                Assert.That(found!.Id, Is.EqualTo(added.Value));
                Assert.That(found.PublicId, Is.EqualTo(created.PublicId));
            });
        }
        else
        {
            Assert.That(found, Is.Null);
        }
    }

    [Test]
    [Explicit("Pending trash repository implementation.")]
    [Category("TrashRepositoryPendingContract")]
    [Property("CaseId", "RP-74-DB-05")]
    public async Task FindUnfinishedAsync_WithDuplicateUnfinishedRows_ShouldPropagateInvalidOperationException()
    {
        var file = await database.InsertFileAsync(database.MountId, null, "doc.txt");
        await data.InsertOperationAsync(
            TrashOperationType.Trash, file, TrashOperationStatus.Failed,
            lastErrorCode: ErrorCodes.Trash.RetryExhausted);
        await data.InsertOperationAsync(TrashOperationType.Trash, file, TrashOperationStatus.Pending);
        var before = await data.ReadOperationRowsAsync();
        await using var scope = database.CreateScope();
        await using var holder = await FolderRepositoryLocking.HoldAsync(
            scope, database.MountId, ContentTreeLockMode.Exclusive);

        Assert.ThrowsAsync<InvalidOperationException>(
            async () => await scope.TrashReader.FindUnfinishedAsync(
                database.MountId, file.Id, TrashOperationType.Trash));

        var after = await data.ReadOperationRowsAsync();
        Assert.Multiple(() =>
        {
            Assert.That(after, Has.Count.EqualTo(2));
            Assert.That(after, Is.EqualTo(before));
            Assert.That(after.Select(row => row.Status), Is.EquivalentTo(new[] { "FAILED", "PENDING" }));
            Assert.That(after.Select(row => row.FileId), Is.All.EqualTo(file.Id));
        });
    }

    [Test]
    [Explicit("Pending trash repository implementation.")]
    [Category("TrashRepositoryPendingContract")]
    [Property("CaseId", "RP-75-DB-01")]
    public async Task ReadFailedPageAsync_ShouldReadOnlyFailedOperationsWithTheirIdentifiers()
    {
        var waitingFile = await database.InsertFileAsync(database.MountId, null, "waiting.txt");
        var foreignFile = await database.InsertFileAsync(database.ForeignMountId, null, "foreign.txt");
        var waiting = await data.InsertOperationAsync(
            TrashOperationType.Trash, waitingFile, TrashOperationStatus.Failed,
            updatedAt: UpdatedAt.AddMinutes(-10),
            lastErrorCode: ErrorCodes.Trash.StorageDeleteFailed);
        var exhausted = await data.InsertOperationAsync(
            TrashOperationType.Purge, foreignFile, TrashOperationStatus.Failed,
            requestedByUserId: null,
            updatedAt: UpdatedAt.AddMinutes(-20),
            lastErrorCode: ErrorCodes.Trash.RetryExhausted);
        var pendingTarget = await database.InsertFileAsync(database.MountId, null, "pending.txt");
        var processingTarget = await database.InsertFileAsync(database.MountId, null, "processing.txt");
        var completedTarget = await database.InsertFileAsync(database.MountId, null, "completed.txt");
        await data.InsertOperationAsync(
            TrashOperationType.Trash, pendingTarget, TrashOperationStatus.Pending,
            updatedAt: UpdatedAt.AddMinutes(10));
        await data.InsertOperationAsync(
            TrashOperationType.Restore, processingTarget, TrashOperationStatus.Processing,
            updatedAt: UpdatedAt.AddMinutes(10));
        await data.InsertOperationAsync(
            TrashOperationType.Purge, completedTarget, TrashOperationStatus.Completed,
            updatedAt: UpdatedAt.AddMinutes(10));
        var rows = (await data.ReadOperationRowsAsync()).ToDictionary(row => row.Id);
        await using var scope = database.CreateScope();

        var page = RequireSuccess(await scope.TrashReader.ReadFailedPageAsync(null, 2));

        Assert.Multiple(() =>
        {
            Assert.That(page.Items.Select(item => item.Operation.Id), Is.EqualTo(new[] { waiting.Id, exhausted.Id }));
            Assert.That(page.NextCursor, Is.Null);
            Assert.That(page.Items.Select(item => item.Operation.PublicId),
                Is.EquivalentTo(new[] { waiting.PublicId, exhausted.PublicId }));
        });
        foreach (var item in page.Items)
        {
            var row = rows[item.Operation.Id];
            TrashRepositoryAssertions.AssertOperationMatchesRow(item.Operation, row);
            Assert.Multiple(() =>
            {
                Assert.That(item.SpacePublicId, Is.EqualTo(row.SpacePublicId));
                Assert.That(item.MountPublicId, Is.EqualTo(row.MountPublicId));
                Assert.That(item.Operation.Status, Is.EqualTo(TrashOperationStatus.Failed));
            });
        }
        var systemItem = page.Items.Single(item => item.Operation.Id == exhausted.Id);
        Assert.Multiple(() =>
        {
            Assert.That(systemItem.Operation.RequestedByUserId, Is.Null);
            Assert.That(systemItem.Operation.RequesterPublicId, Is.Null);
        });
    }

    [Test]
    [Explicit("Pending trash repository implementation.")]
    [Category("TrashRepositoryPendingContract")]
    [Property("CaseId", "RP-75-DB-02")]
    public async Task ReadFailedPageAsync_ShouldContinueWithoutGapAfterBoundaryOperationRestarts()
    {
        var targets = new List<SeededEntry>();
        for (var index = 0; index < 4; index++)
        {
            targets.Add(await database.InsertFileAsync(database.MountId, null, $"file-{index}.txt"));
        }

        var c = await data.InsertOperationAsync(
            TrashOperationType.Trash, targets[0], TrashOperationStatus.Failed,
            publicId: PublicId(19), updatedAt: UpdatedAt.AddHours(1));
        var d = await data.InsertOperationAsync(
            TrashOperationType.Trash, targets[1], TrashOperationStatus.Failed,
            publicId: PublicId(10), updatedAt: UpdatedAt);
        var b = await data.InsertOperationAsync(
            TrashOperationType.Trash, targets[2], TrashOperationStatus.Failed,
            publicId: PublicId(20), updatedAt: UpdatedAt.AddHours(1));
        var a = await data.InsertOperationAsync(
            TrashOperationType.Trash, targets[3], TrashOperationStatus.Failed,
            publicId: PublicId(30), updatedAt: UpdatedAt.AddHours(2));
        await using var scope = database.CreateScope();

        var first = RequireSuccess(await scope.TrashReader.ReadFailedPageAsync(null, 2));
        Assert.Multiple(() =>
        {
            Assert.That(first.Items.Select(item => item.Operation.Id), Is.EqualTo(new[] { a.Id, b.Id }));
            Assert.That(first.NextCursor, Is.Not.Null);
        });

        await using (var sql = await database.OpenConnectionAsync())
        {
            await sql.ExecuteAsync("""
                UPDATE trash_operations
                SET status = 'PENDING'::trash_operation_status_t, attempt = 0, worker_id = NULL,
                    lease_expires_at = NULL, started_at = NULL, completed_at = NULL, updated_at = @UpdatedAt
                WHERE id = @Id
                """, new { b.Id, UpdatedAt = FolderRepositoryTestDatabase.UpdatedAt.AddHours(3) });
        }

        var second = RequireSuccess(await scope.TrashReader.ReadFailedPageAsync(first.NextCursor, 2));

        Assert.Multiple(() =>
        {
            Assert.That(second.Items.Select(item => item.Operation.Id), Is.EqualTo(new[] { c.Id, d.Id }));
            Assert.That(second.NextCursor, Is.Null);
        });
    }

    [Test]
    [Explicit("Pending trash repository implementation.")]
    [Category("TrashRepositoryPendingContract")]
    [Property("CaseId", "RP-75-DB-03")]
    public async Task ReadFailedPageAsync_ShouldReturnEmptyPageWithoutCursorWhenNoFailedOperationsExist()
    {
        await using var scope = database.CreateScope();

        var page = RequireSuccess(await scope.TrashReader.ReadFailedPageAsync(null, 2));

        Assert.Multiple(() =>
        {
            Assert.That(page.Items, Is.Empty);
            Assert.That(page.NextCursor, Is.Null);
        });
    }

    [Test]
    [Explicit("Pending trash repository implementation.")]
    [Category("TrashRepositoryPendingContract")]
    [Property("CaseId", "RP-75-DB-04")]
    public async Task ReadFailedPageAsync_ShouldReturnCursorInvalidForMalformedOrPositionlessTokens()
    {
        var file = await database.InsertFileAsync(database.MountId, null, "failed.txt");
        await data.InsertOperationAsync(TrashOperationType.Trash, file, TrashOperationStatus.Failed);
        await using var scope = database.CreateScope();

        var malformed = await scope.TrashReader.ReadFailedPageAsync("not-a-cursor", 2);
        var missingTimestamp = await scope.TrashReader.ReadFailedPageAsync(
            KeysetCursor.Issue(Guid.CreateVersion7()), 2);

        FolderRepositoryAssertions.AssertErrorCode(malformed, ErrorCodes.Common.CursorInvalid);
        FolderRepositoryAssertions.AssertErrorCode(missingTimestamp, ErrorCodes.Common.CursorInvalid);
    }

    [Test]
    [Explicit("Pending trash repository implementation.")]
    [Category("TrashRepositoryPendingContract")]
    [Property("CaseId", "RP-75-DB-05")]
    public async Task ReadFailedPageAsync_ShouldReadFailedOperationsAcrossAllSpaceAndMountStates()
    {
        var activeSpaceFile = await database.InsertFileAsync(database.MountId, null, "active-space.txt");
        await data.SetMountStatusAsync(database.MountId, MountStatus.Archived, FolderRepositoryTestDatabase.CreatedAt);
        var activeSpaceOperation = await data.InsertOperationAsync(
            TrashOperationType.Trash, activeSpaceFile, TrashOperationStatus.Failed,
            updatedAt: UpdatedAt.AddHours(4));

        var archivedSpace = await data.InsertSpaceAsync(SpaceStatus.Archived, FolderRepositoryTestDatabase.CreatedAt);
        var archivedMount = await data.InsertMountAsync(archivedSpace.Id, "Archived space mount");
        var archivedSpaceFile = await database.InsertFileAsync(archivedMount.Id, null, "archived-space.txt");
        var archivedSpaceOperation = await data.InsertOperationAsync(
            TrashOperationType.Trash, archivedSpaceFile, TrashOperationStatus.Failed,
            updatedAt: UpdatedAt.AddHours(3));

        var deletingSpace = await data.InsertSpaceAsync(SpaceStatus.Deleting, FolderRepositoryTestDatabase.CreatedAt);
        var deletingMount = await data.InsertMountAsync(deletingSpace.Id, "Deleting space mount");
        var deletingSpaceFile = await database.InsertFileAsync(deletingMount.Id, null, "deleting-space.txt");
        var deletingSpaceOperation = await data.InsertOperationAsync(
            TrashOperationType.Trash, deletingSpaceFile, TrashOperationStatus.Failed,
            updatedAt: UpdatedAt.AddHours(2));

        var deletedSpace = await data.InsertSpaceAsync(SpaceStatus.Deleted, FolderRepositoryTestDatabase.CreatedAt);
        var deletedMount = await data.InsertMountAsync(deletedSpace.Id, "Deleted space mount");
        var deletedSpaceFile = await database.InsertFileAsync(deletedMount.Id, null, "deleted-space.txt");
        var deletedSpaceOperation = await data.InsertOperationAsync(
            TrashOperationType.Trash, deletedSpaceFile, TrashOperationStatus.Failed,
            updatedAt: UpdatedAt.AddHours(1));

        var rows = (await data.ReadOperationRowsAsync()).ToDictionary(row => row.Id);
        await using var scope = database.CreateScope();

        var first = RequireSuccess(await scope.TrashReader.ReadFailedPageAsync(null, 2));
        var second = RequireSuccess(await scope.TrashReader.ReadFailedPageAsync(first.NextCursor, 2));
        var items = first.Items.Concat(second.Items).ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(first.Items, Has.Count.EqualTo(2));
            Assert.That(first.NextCursor, Is.Not.Null);
            Assert.That(second.Items, Has.Count.EqualTo(2));
            Assert.That(second.NextCursor, Is.Null);
            Assert.That(items.Select(item => item.Operation.Id).Distinct().Count(), Is.EqualTo(4));
            Assert.That(items.Select(item => item.Operation.Id), Is.EqualTo(new[]
            {
                activeSpaceOperation.Id,
                archivedSpaceOperation.Id,
                deletingSpaceOperation.Id,
                deletedSpaceOperation.Id,
            }));
        });
        foreach (var item in items)
        {
            var row = rows[item.Operation.Id];
            Assert.Multiple(() =>
            {
                Assert.That(item.SpacePublicId, Is.EqualTo(row.SpacePublicId));
                Assert.That(item.MountPublicId, Is.EqualTo(row.MountPublicId));
            });
        }
    }

    private static Guid PublicId(int ordinal) =>
        Guid.Parse($"00000000-0000-7000-8000-{ordinal:D12}");
}
