using CloudSharp.Core.Domain.TrashOperations.Event;
using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using CloudSharp.Core.Abstractions.Persistence.Trash;
using CloudSharp.Core.Abstractions.Persistence.Workers;
using CloudSharp.Core.Abstractions.Storage;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.ShareLinks;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.Domain.TrashOperations;
using CloudSharp.Core.Domain.Workers;
using CloudSharp.Core.Messaging;
using CloudSharp.Core.Tests.TestSupport.Builders;
using CloudSharp.Core.Tests.UseCases.Files;
using CloudSharp.Core.Tests.UseCases.Folders;
using CloudSharp.Core.Tests.UseCases.Workers;
using CloudSharp.Core.UseCases.Trash.Dtos;
using CloudSharp.Core.UseCases.Trash.Processing;
using CloudSharp.TestSupport.Fakes;
using FluentResults;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using static CloudSharp.Core.Tests.UseCases.Files.FileTestData;
using static CloudSharp.Core.Tests.UseCases.Folders.FolderTestData;
using File = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Core.Tests.UseCases.Trash.Processing;

[TestFixture]
public class ProcessTrashOperationUseCaseTests
{
    private const string WorkerId = "trash-worker-1";
    private static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(2);
    private const int MaxAttempts = 5;
    private const long OtherOperationId = 906;

    [TestCase(TrashOperationType.Trash, ContentLifecycleStatus.Trashed, typeof(TreeTrashed))]
    [TestCase(TrashOperationType.Restore, ContentLifecycleStatus.Active, typeof(TreeRestored))]
    public async Task ExecuteAsync_ShouldAdvanceChildrenBeforeCompletingRoot(
        TrashOperationType type, ContentLifecycleStatus finalStatus, Type completion)
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var restoring = type == TrashOperationType.Restore;
        var root = Snapshot(101, status: restoring ? ContentLifecycleStatus.Restoring : ContentLifecycleStatus.Trashing);
        var child = StoredFile(parent: root, status: restoring ? ContentLifecycleStatus.Trashed : ContentLifecycleStatus.Active);
        harness.SeedFolders(root);
        var operation = TrashTestData.Operation(TrashTestData.Target(root), root.Folder.Id, type,
            id: restoring ? TrashTestData.NewOperationId : TrashTestData.ExistingOperationId) with
        {
            Attempt = 1, LastErrorCode = ErrorCodes.Common.DependencyUnavailable,
        };
        harness.Operations.Seed(operation);
        var ports = new WorkerPorts(harness, new TrashTreeBatch([], [child.File], "next-position"));
        var useCase = UseCase(harness, ports);

        // Act
        var result = await useCase.ExecuteAsync(new ProcessTrashOperationCommand(operation.PublicId, WorkerId));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(harness.Operations.EarlierChecks, Is.EqualTo(new[] { operation }));
        var claim = harness.Operations.Updates.First();
        Assert.That(claim.Observed, Is.EqualTo(operation));
        Assert.That(claim.Change.Status, Is.EqualTo(TrashOperationStatus.Processing));
        Assert.That(claim.Change.WorkerId, Is.EqualTo(WorkerId));
        Assert.That(claim.Change.LeaseExpiresAt, Is.EqualTo(Now + LeaseDuration));
        Assert.That(claim.Change.Attempt, Is.EqualTo(operation.Attempt + 1));

        var batch = harness.Operations.Updates.Select(update => update.Change)
            .Single(change => change.Status == TrashOperationStatus.Processing && change.Cursor == "next-position");
        Assert.That(batch.ProcessedCount, Is.EqualTo(1L));
        Assert.That(ports.TreeReads.Select(read => read.Operation.Cursor), Is.EqualTo(new[] { null, "next-position" }));
        if (restoring)
        {
            Assert.That(ports.TreeReads.Select(read => read.OriginalTrashOperationId),
                Is.All.EqualTo(root.Folder.TrashOperationId));
        }

        Assert.That(harness.UpdatedEntryIds, Is.EqualTo(new[] { child.File.Id, root.Folder.Id }));
        long? expectedReference = restoring ? null : operation.Id;
        DateTimeOffset? expectedTrashedAt = restoring ? null : Now;
        var childWrite = harness.FileUpdates.Single();
        Assert.That(childWrite.Entry.LifecycleStatus, Is.EqualTo(finalStatus));
        Assert.That(childWrite.Entry.ParentFolderId, Is.EqualTo(root.Folder.Id));
        Assert.That(childWrite.Entry.TrashOperationId, Is.EqualTo(expectedReference));
        Assert.That(childWrite.Entry.TrashedAt, Is.EqualTo(expectedTrashedAt));
        Assert.That(childWrite.ExpectedVersion, Is.EqualTo(child.File.Version));
        var rootWrite = harness.FolderUpdates.Single().Entry;
        Assert.That(rootWrite.Status, Is.EqualTo(finalStatus));
        Assert.That(rootWrite.TrashOperationId, Is.EqualTo(expectedReference));
        Assert.That(rootWrite.TrashedAt, Is.EqualTo(expectedTrashedAt));
        var completed = harness.Operations.Updates.Last().Change;
        Assert.That(completed.Status, Is.EqualTo(TrashOperationStatus.Completed));
        Assert.That(completed.ProcessedCount, Is.EqualTo(2L));
        Assert.That(completed.LastErrorCode, Is.Null);
        Assert.That(harness.Effects.Events, Is.EqualTo(new[] { (completion, operation.PublicId) }));
        Assert.That(harness.Locks, Is.Empty);
    }

    [Test]
    public async Task ExecuteAsync_ShouldRereadBatchAfterAVersionConflict()
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var root = Snapshot(101, status: ContentLifecycleStatus.Trashing);
        var child = StoredFile(parent: root);
        // 검사 판정처럼 휴지통 처리 중에도 허용된 쓰기가 그 사이 자식의 버전을 올렸다.
        var changed = StoredFile(parent: root, version: child.File.Version + 1);
        harness.SeedFolders(root);
        var operation = TrashTestData.Operation(TrashTestData.Target(root), root.Folder.Id);
        harness.Operations.Seed(operation);
        harness.UnitOfWork.SaveChangesFailureFactory = _ =>
            harness.FileUpdates.Count == 1 ? CommonError.PreconditionFailed() : null;
        var ports = new WorkerPorts(harness,
            new TrashTreeBatch([], [child.File], null), new TrashTreeBatch([], [changed.File], null));
        var useCase = UseCase(harness, ports);

        // Act
        var result = await useCase.ExecuteAsync(new(operation.PublicId, WorkerId));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value,
            Is.EqualTo(new ProcessTrashOperationResultDto(TrashOperationStatus.Completed, null, null)));
        Assert.That(harness.FileUpdates.Select(update => update.ExpectedVersion),
            Is.EqualTo(new[] { child.File.Version, changed.File.Version }));
        Assert.That(harness.Transaction.RollbackCount, Is.EqualTo(1));
        var completed = harness.Operations.Updates.Last().Change;
        Assert.That(completed.Status, Is.EqualTo(TrashOperationStatus.Completed));
        Assert.That(completed.Attempt, Is.EqualTo(operation.Attempt + 1));
        Assert.That(completed.ProcessedCount, Is.EqualTo(2L));
        Assert.That(harness.Effects.Events,
            Is.EqualTo(new[] { (typeof(TreeTrashed), operation.PublicId) }));
    }

    [TestCase(TrashOperationType.Trash, ContentLifecycleStatus.Active, TrashTestData.ExistingOperationId)]
    [TestCase(TrashOperationType.Trash, ContentLifecycleStatus.Trashing, OtherOperationId)]
    [TestCase(TrashOperationType.Restore, ContentLifecycleStatus.Trashed, TrashTestData.NewOperationId)]
    [TestCase(TrashOperationType.Purge, ContentLifecycleStatus.Trashed, TrashTestData.ExistingOperationId)]
    public async Task ExecuteAsync_ShouldFailOperationWhoseRootDoesNotMatch(
        TrashOperationType type, ContentLifecycleStatus rootStatus, long operationId)
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var root = Snapshot(101, status: rootStatus);
        harness.SeedFolders(root);
        var operation = TrashTestData.Operation(TrashTestData.Target(root), root.Folder.Id, type, id: operationId);
        harness.Operations.Seed(operation);
        var ports = new WorkerPorts(harness);
        var useCase = UseCase(harness, ports);

        // Act
        var result = await useCase.ExecuteAsync(new(operation.PublicId, WorkerId));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value, Is.EqualTo(new ProcessTrashOperationResultDto(
            TrashOperationStatus.Failed, ErrorCodes.Trash.InvalidState, ErrorCodes.Trash.InvalidState)));
        var failed = harness.Operations.Updates.Last().Change;
        Assert.That(failed.Status, Is.EqualTo(TrashOperationStatus.Failed));
        Assert.That(failed.Attempt, Is.EqualTo(operation.Attempt + 1));
        Assert.That(failed.LastErrorCode, Is.EqualTo(ErrorCodes.Trash.InvalidState));
        Assert.That(ports.TreeReads, Is.Empty);
        Assert.That(harness.UpdatedEntryIds, Is.Empty);
        Assert.That(harness.Effects.Events,
            Is.EqualTo(new[] { (typeof(TrashOperationFailed), operation.PublicId) }));
    }

    [Test]
    public async Task ExecuteAsync_ShouldLeaveRootPendingBehindEarlierDescendant()
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var root = Snapshot(101, status: ContentLifecycleStatus.Trashing);
        harness.SeedFolders(root);
        var operation = TrashTestData.Operation(TrashTestData.Target(root), root.Folder.Id);
        harness.Operations.Seed(operation);
        harness.Operations.HasEarlierUnfinishedDescendant = true;
        var ports = new WorkerPorts(harness);
        var useCase = UseCase(harness, ports);

        // Act
        var result = await useCase.ExecuteAsync(new(operation.PublicId, WorkerId));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(harness.Operations.EarlierChecks, Is.EqualTo(new[] { operation }));
        Assert.That(ports.TreeReads, Is.Empty);
        Assert.That(ports.StorageDeletes, Is.Empty);
        harness.AssertNoWrites();
    }

    [Test]
    public async Task ExecuteAsync_ShouldRollBackBatchIfReclaimedLeaseIsLost()
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var root = Snapshot(101, status: ContentLifecycleStatus.Trashing);
        var child = StoredFile(parent: root);
        harness.SeedFolders(root);
        var expired = TrashTestData.Operation(TrashTestData.Target(root), root.Folder.Id,
            status: TrashOperationStatus.Processing) with
        {
            WorkerId = "previous-worker", LeaseExpiresAt = Now.AddSeconds(-1), Attempt = 1, Cursor = "saved-position",
        };
        harness.Operations.Seed(expired);
        harness.Operations.AcceptUpdate = next => next.ProcessedCount == expired.ProcessedCount;
        var ports = new WorkerPorts(harness, new TrashTreeBatch([], [child.File], "next-position"));
        var useCase = UseCase(harness, ports);

        // Act
        await useCase.ExecuteAsync(new(expired.PublicId, WorkerId));

        // Assert
        Assert.That(harness.Operations.EarlierChecks, Is.Empty);
        var claim = harness.Operations.Updates.First();
        Assert.That(claim.Observed, Is.EqualTo(expired));
        Assert.That(claim.Change.WorkerId, Is.EqualTo(WorkerId));
        Assert.That(claim.Change.Attempt, Is.EqualTo(expired.Attempt + 1));
        Assert.That(ports.TreeReads.First().Operation.Cursor, Is.EqualTo("saved-position"));
        Assert.That(harness.FolderUpdates, Is.Empty);
        Assert.That(harness.Effects.Events, Is.Empty);
        Assert.That(harness.Operations.Updates.Select(update => update.Change.Status),
            Is.All.EqualTo(TrashOperationStatus.Processing));
        Assert.That(harness.Transaction.RollbackCount, Is.EqualTo(1));
    }

    [TestCase(TrashOperationStatus.Processing)]
    [TestCase(TrashOperationStatus.Completed)]
    public async Task ExecuteAsync_ShouldSkipWorkThatCannotBeClaimed(TrashOperationStatus status)
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var completed = status == TrashOperationStatus.Completed;
        var root = Snapshot(101, status: completed ? ContentLifecycleStatus.Trashed : ContentLifecycleStatus.Trashing);
        harness.SeedFolders(root);
        var operation = TrashTestData.Operation(TrashTestData.Target(root), root.Folder.Id, status: status) with
        {
            Attempt = 1,
            WorkerId = completed ? null : "other-worker",
            LeaseExpiresAt = completed ? null : Now + LeaseDuration,
        };
        harness.Operations.Seed(operation);
        var ports = new WorkerPorts(harness);
        var useCase = UseCase(harness, ports);

        // Act
        var result = await useCase.ExecuteAsync(new(operation.PublicId, WorkerId));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(ports.TreeReads, Is.Empty);
        Assert.That(ports.StorageDeletes, Is.Empty);
        harness.AssertNoWrites();
    }

    [Test]
    public async Task ExecuteAsync_ShouldRecordStorageFailureAndLeaveFilePurging()
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var file = StoredFile(status: ContentLifecycleStatus.Purging);
        harness.Files.Seed(file);
        var operation = TrashTestData.Operation(TrashTestData.Target(file), file.File.Id, TrashOperationType.Purge);
        harness.Operations.Seed(operation);
        var ports = new WorkerPorts(harness) { DeleteFailure = new Error("Storage deletion failed.") };
        var useCase = UseCase(harness, ports);

        // Act
        var result = await useCase.ExecuteAsync(new(operation.PublicId, WorkerId));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value, Is.EqualTo(new ProcessTrashOperationResultDto(
            TrashOperationStatus.Failed, ErrorCodes.Trash.StorageDeleteFailed, ErrorCodes.Trash.StorageDeleteFailed)));
        Assert.That(ports.StorageDeletes, Is.EqualTo(new[] { file.File.Id }));
        var failed = harness.Operations.Updates.Last().Change;
        Assert.That(failed.Status, Is.EqualTo(TrashOperationStatus.Failed));
        Assert.That(failed.Attempt, Is.EqualTo(operation.Attempt + 1));
        Assert.That(failed.LastErrorCode, Is.EqualTo(ErrorCodes.Trash.StorageDeleteFailed));
        Assert.That(failed.ProcessedCount, Is.Zero);
        Assert.That(harness.UpdatedEntryIds, Is.Empty);
        Assert.That(ports.Spaces.UpdateCalls, Is.Empty);
        Assert.That(harness.Effects.Events,
            Is.EqualTo(new[] { (typeof(TrashOperationFailed), operation.PublicId) }));
    }

    [Test]
    public async Task ExecuteAsync_ShouldRecordRetryExhaustedWhenFinalAttemptFails()
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var ancestor = Snapshot(100, status: ContentLifecycleStatus.Trashing);
        var file = StoredFile(parent: ancestor, status: ContentLifecycleStatus.Purging);
        harness.SeedFolders(ancestor);
        harness.Files.Seed(file);
        var operation = TrashTestData.Operation(TrashTestData.Target(file), file.File.Id, TrashOperationType.Purge) with
        {
            Attempt = MaxAttempts - 1, LastErrorCode = ErrorCodes.Trash.StorageDeleteFailed,
        };
        harness.Operations.Seed(operation);
        harness.Operations.Waiting = [WaitingOperation(ancestor)];
        var ports = new WorkerPorts(harness) { DeleteFailure = new Error("Storage deletion failed.") };
        var useCase = UseCase(harness, ports);

        // Act
        var result = await useCase.ExecuteAsync(new(operation.PublicId, WorkerId));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value, Is.EqualTo(new ProcessTrashOperationResultDto(
            TrashOperationStatus.Failed, ErrorCodes.Trash.RetryExhausted, ErrorCodes.Trash.StorageDeleteFailed)));
        var exhausted = harness.Operations.Updates.Last().Change;
        Assert.That(exhausted.Status, Is.EqualTo(TrashOperationStatus.Failed));
        Assert.That(exhausted.Attempt, Is.EqualTo(MaxAttempts));
        Assert.That(exhausted.LastErrorCode, Is.EqualTo(ErrorCodes.Trash.RetryExhausted));
        Assert.That(harness.UpdatedEntryIds, Is.Empty);
        Assert.That(ports.Spaces.UpdateCalls, Is.Empty);
        Assert.That(harness.Effects.Events,
            Is.EqualTo(new[] { (typeof(TrashOperationFailed), operation.PublicId) }));
    }

    [Test]
    public async Task ExecuteAsync_ShouldReleaseUsageAndCompletePurgeAfterObjectDeletion()
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var file = StoredFile(status: ContentLifecycleStatus.Purging);
        harness.Files.Seed(file);
        var operation = TrashTestData.Operation(TrashTestData.Target(file), file.File.Id, TrashOperationType.Purge);
        harness.Operations.Seed(operation);
        var ports = new WorkerPorts(harness);
        var space = TestSpaceAuthorizationSnapshots.Space(
            status: SpaceStatus.Archived, usedBytes: file.File.SizeBytes + 100L, version: 9);
        ports.Spaces.Seed(space);
        var useCase = UseCase(harness, ports);

        // Act
        var result = await useCase.ExecuteAsync(new(operation.PublicId, WorkerId));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(ports.StorageDeletes, Is.EqualTo(new[] { file.File.Id }));
        var fileUpdate = harness.FileUpdates.Single();
        Assert.That(fileUpdate.Entry.LifecycleStatus, Is.EqualTo(ContentLifecycleStatus.Purged));
        Assert.That(fileUpdate.Entry.PurgedAt, Is.EqualTo(Now));
        Assert.That(fileUpdate.ExpectedVersion, Is.EqualTo(file.File.Version));
        var usageUpdate = ports.Spaces.UpdateCalls.Single();
        Assert.That(usageUpdate.Space.UsedBytes, Is.EqualTo(100L));
        Assert.That(usageUpdate.ExpectedVersion, Is.EqualTo(space.Version));
        Assert.That(harness.Operations.Updates.Last().Change.Status, Is.EqualTo(TrashOperationStatus.Completed));
        Assert.That(harness.Effects.Events,
            Is.EqualTo(new[] { (typeof(TreePurged), operation.PublicId) }));
    }

    [Test]
    public async Task ExecuteAsync_ShouldPurgeFolderDescendantsBeforeCompletingRoot()
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var root = Snapshot(101, status: ContentLifecycleStatus.Purging);
        var child = StoredFile(parent: root, status: ContentLifecycleStatus.Trashed);
        harness.SeedFolders(root);
        var operation = TrashTestData.Operation(TrashTestData.Target(root), root.Folder.Id, TrashOperationType.Purge);
        harness.Operations.Seed(operation);
        var ports = new WorkerPorts(harness, new TrashTreeBatch([], [child.File], null));
        var space = TestSpaceAuthorizationSnapshots.Space(usedBytes: child.File.SizeBytes + 100L, version: 9);
        ports.Spaces.Seed(space);
        var useCase = UseCase(harness, ports);

        // Act
        var result = await useCase.ExecuteAsync(new(operation.PublicId, WorkerId));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value,
            Is.EqualTo(new ProcessTrashOperationResultDto(TrashOperationStatus.Completed, null, null)));
        Assert.That(ports.TreeReads.Select(read => read.OriginalTrashOperationId), Is.All.Null);
        Assert.That(harness.UpdatedEntryIds, Is.EqualTo(new[] { child.File.Id, child.File.Id, root.Folder.Id }));
        Assert.That(harness.FileUpdates.Select(update => update.Entry.LifecycleStatus),
            Is.EqualTo(new[] { ContentLifecycleStatus.Purging, ContentLifecycleStatus.Purged }));
        Assert.That(harness.FileUpdates[0].ExpectedVersion, Is.EqualTo(child.File.Version));
        Assert.That(harness.FileUpdates[1].Entry.PurgedAt, Is.EqualTo(Now));
        Assert.That(ports.StorageDeletes, Is.EqualTo(new[] { child.File.Id }));
        var usageUpdate = ports.Spaces.UpdateCalls.Single();
        Assert.That(usageUpdate.Space.UsedBytes, Is.EqualTo(100L));
        Assert.That(usageUpdate.ExpectedVersion, Is.EqualTo(space.Version));
        var rootWrite = harness.FolderUpdates.Single().Entry;
        Assert.That(rootWrite.Status, Is.EqualTo(ContentLifecycleStatus.Purged));
        Assert.That(rootWrite.PurgedAt, Is.EqualTo(Now));
        var completed = harness.Operations.Updates.Last().Change;
        Assert.That(completed.Status, Is.EqualTo(TrashOperationStatus.Completed));
        Assert.That(completed.ProcessedCount, Is.EqualTo(2L));
        Assert.That(harness.Effects.Events,
            Is.EqualTo(new[] { (typeof(TreePurged), operation.PublicId) }));
        Assert.That(harness.Transaction.RollbackCount, Is.Zero);
    }

    [Test]
    public async Task ExecuteAsync_ShouldRevokeShareLinksInEachPurgeTransaction()
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var root = Snapshot(101, status: ContentLifecycleStatus.Purging);
        var child = StoredFile(parent: root, status: ContentLifecycleStatus.Trashed);
        harness.SeedFolders(root);
        var operation = TrashTestData.Operation(TrashTestData.Target(root), root.Folder.Id, TrashOperationType.Purge);
        harness.Operations.Seed(operation);
        var ports = new WorkerPorts(harness, new TrashTreeBatch([], [child.File], null));
        ports.Spaces.Seed(TestSpaceAuthorizationSnapshots.Space(usedBytes: child.File.SizeBytes));
        var revoker = new RecordingShareLinkRevoker(harness.Session);
        var targetsAtSave = new List<(int Purged, int Revoked)>();
        harness.UnitOfWork.BeforeSaveChanges += _ => targetsAtSave.Add((
            harness.FileUpdates.Count(update => update.Entry.LifecycleStatus == ContentLifecycleStatus.Purged)
                + harness.FolderUpdates.Count(update => update.Entry.Status == ContentLifecycleStatus.Purged),
            revoker.Calls.Sum(call => call.Targets.Length)));
        var useCase = UseCase(harness, ports, revoker);

        // Act
        var result = await useCase.ExecuteAsync(new(operation.PublicId, WorkerId));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value.Status, Is.EqualTo(TrashOperationStatus.Completed));
        Assert.That(revoker.Calls.SelectMany(call => call.Targets), Is.EqualTo(new[]
        {
            ShareLinkTarget.File(SpaceId, MountId, child.File.Id),
            ShareLinkTarget.Folder(SpaceId, MountId, root.Folder.Id),
        }));
        Assert.That(revoker.Calls.Select(call => call.Now), Is.All.EqualTo(Now));
        Assert.That(targetsAtSave, Has.Some.EqualTo((1, 1)).And.Some.EqualTo((2, 2)));
        Assert.That(targetsAtSave.Where(call => call.Purged != call.Revoked), Is.Empty);
    }

    [Test]
    public async Task ExecuteAsync_ShouldRollbackPurgeWhenShareLinkRevocationFails()
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var root = Snapshot(101, status: ContentLifecycleStatus.Purging);
        harness.SeedFolders(root);
        var operation = TrashTestData.Operation(TrashTestData.Target(root), root.Folder.Id, TrashOperationType.Purge);
        harness.Operations.Seed(operation);
        var revoker = new RecordingShareLinkRevoker(harness.Session) { Failure = CommonError.DependencyUnavailable() };
        var useCase = UseCase(harness, new WorkerPorts(harness), revoker);

        // Act
        var result = await useCase.ExecuteAsync(new(operation.PublicId, WorkerId));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value.Status, Is.EqualTo(TrashOperationStatus.Failed));
        Assert.That(result.Value.LastErrorCode, Is.EqualTo(ErrorCodes.Common.DependencyUnavailable));
        Assert.That(revoker.Calls.Single().Targets,
            Is.EqualTo(new[] { ShareLinkTarget.Folder(SpaceId, MountId, root.Folder.Id) }));
        Assert.That(harness.Transaction.RollbackCount, Is.EqualTo(1));
        Assert.That(harness.Effects.Events,
            Is.EqualTo(new[] { (typeof(TrashOperationFailed), operation.PublicId) }));
    }

    [TestCase(TrashOperationType.Trash, ContentLifecycleStatus.Trashing)]
    [TestCase(TrashOperationType.Restore, ContentLifecycleStatus.Restoring)]
    public async Task ExecuteAsync_ShouldKeepShareLinksDuringReversibleChange(
        TrashOperationType type, ContentLifecycleStatus status)
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var root = Snapshot(101, status: status);
        harness.SeedFolders(root);
        var operation = TrashTestData.Operation(TrashTestData.Target(root), root.Folder.Id, type);
        harness.Operations.Seed(operation);
        var revoker = new RecordingShareLinkRevoker(harness.Session);
        var useCase = UseCase(harness, new WorkerPorts(harness), revoker);

        // Act
        var result = await useCase.ExecuteAsync(new(operation.PublicId, WorkerId));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value.Status, Is.EqualTo(TrashOperationStatus.Completed));
        Assert.That(revoker.Calls, Is.Empty);
    }

    [Test]
    public async Task ExecuteAsync_ShouldRedeliverOperationsWaitingOnTheCompletedRoot()
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var ancestor = Snapshot(100, status: ContentLifecycleStatus.Trashing);
        var root = Snapshot(101, parent: ancestor, status: ContentLifecycleStatus.Trashing);
        harness.SeedFolders(ancestor, root);
        var operation = TrashTestData.Operation(TrashTestData.Target(root), root.Folder.Id);
        harness.Operations.Seed(operation);
        var waiting = WaitingOperation(ancestor);
        harness.Operations.Waiting = [waiting];
        var ports = new WorkerPorts(harness);
        var useCase = UseCase(harness, ports);

        // Act
        var result = await useCase.ExecuteAsync(new(operation.PublicId, WorkerId));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value,
            Is.EqualTo(new ProcessTrashOperationResultDto(TrashOperationStatus.Completed, null, null)));
        Assert.That(harness.Operations.Updates.Last().Change.Status, Is.EqualTo(TrashOperationStatus.Completed));
        Assert.That(harness.Operations.WaitingReads.Select(read => read.PublicId),
            Is.EqualTo(new[] { operation.PublicId }));
        Assert.That(ports.Deliveries.Reads, Is.EqualTo(new[] { ("TrashOperationRequested", waiting.PublicId) }));
        Assert.That(harness.Effects.Events, Is.EquivalentTo(new[]
        {
            (typeof(TreeTrashed), operation.PublicId),
            (typeof(TrashOperationRequested), waiting.PublicId),
        }));
    }

    [TestCase(JobPublicationStatus.Pending, null, 0)]
    [TestCase(JobPublicationStatus.Published, JobExecutionStatus.Processing, 0)]
    [TestCase(JobPublicationStatus.Published, null, 1)]
    public async Task ExecuteAsync_ShouldFinishWithoutWakingAnAncestorWithUnresolvedDelivery(
        JobPublicationStatus publication, JobExecutionStatus? status, int alertCount)
    {
        var harness = new TrashWriteHarness();
        var ancestor = Snapshot(100, status: ContentLifecycleStatus.Trashing);
        var root = Snapshot(101, parent: ancestor, status: ContentLifecycleStatus.Trashing);
        harness.SeedFolders(ancestor, root);
        var operation = TrashTestData.Operation(TrashTestData.Target(root), root.Folder.Id);
        harness.Operations.Seed(operation);
        harness.Operations.Waiting = [WaitingOperation(ancestor)];
        var ports = new WorkerPorts(harness);
        ports.Deliveries.Snapshot = (type, _) => new(PublicId(800), type, 1, null, publication,
            publication == JobPublicationStatus.Published ? Now.AddMinutes(-2) : null, Now,
            status is null ? [] : [new(Consumers.Trash, status.Value, null)]);

        var result = await UseCase(harness, ports).ExecuteAsync(new(operation.PublicId, WorkerId));

        Assert.That(result.Value.Status, Is.EqualTo(TrashOperationStatus.Completed));
        Assert.That(ports.Deliveries.Alerts, Has.Count.EqualTo(alertCount));
        Assert.That(harness.Effects.Events, Is.EqualTo(new[] { (typeof(TreeTrashed), operation.PublicId) }));
    }

    [TestCase("")]
    [TestCase(" ")]
    public async Task ExecuteAsync_ShouldRejectInvalidWorkerIdWithoutDependencyCalls(string workerId)
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var ports = new WorkerPorts(harness);
        var useCase = UseCase(harness, ports);

        // Act
        var result = await useCase.ExecuteAsync(new(PublicId(801), workerId));

        // Assert
        AssertValidationError(result, ErrorCodes.Trash.WorkerIdInvalid, nameof(ProcessTrashOperationCommand.WorkerId));
        Assert.That(ports.TreeReads, Is.Empty);
        Assert.That(ports.StorageDeletes, Is.Empty);
        harness.AssertNoDependencyCalls();
    }

    private static ProcessTrashOperationUseCase UseCase(
        TrashWriteHarness harness, WorkerPorts ports, IShareLinkRevoker? shareLinkRevoker = null) => new(
        harness.Operations, harness.Operations, ports, harness.Folders, harness.Files, harness, harness,
        ports, ports.Spaces, harness.Effects,
        harness.UnitOfWork, harness.Transaction, harness.Clock, new TrashProcessingSettings(LeaseDuration, MaxAttempts),
        shareLinkRevoker ?? new RecordingShareLinkRevoker(harness.Session), ports.Deliveries.Guard);

    private static TrashOperationSnapshot WaitingOperation(FolderReadSnapshot ancestor) =>
        TrashTestData.Operation(TrashTestData.Target(ancestor), ancestor.Folder.Id, id: 905);

    private sealed class RecordingShareLinkRevoker(FakePersistenceSession session) : IShareLinkRevoker
    {
        public List<(ShareLinkTarget[] Targets, DateTimeOffset Now)> Calls { get; } = [];
        public IError? Failure { get; init; }

        public Task<Result> RevokeForPurgedTargetsAsync(
            IReadOnlyCollection<ShareLinkTarget> targets, DateTimeOffset now, CancellationToken cancellationToken = default)
        {
            if (!session.IsTransactionActive)
            {
                throw new InvalidOperationException("Share links are revoked in the purge transaction.");
            }

            Calls.Add((targets.ToArray(), now));
            return Task.FromResult(Failure is { } failure ? Result.Fail(failure) : Result.Ok());
        }
    }

    private sealed class WorkerPorts(TrashWriteHarness harness, params TrashTreeBatch[] batches)
        : ITrashTreeReader, ITrashFileStorageDeleter
    {
        private readonly Queue<TrashTreeBatch> _batches = new(batches);
        public RecordingDeliveries Deliveries { get; } = new();

        public FakeSpaceRepository Spaces { get; } = new();
        public List<(TrashOperationSnapshot Operation, long? OriginalTrashOperationId)> TreeReads { get; } = [];
        public List<long> StorageDeletes { get; } = [];
        public IError? DeleteFailure { get; init; }

        public Task<Result<TrashTreeBatch>> ReadBatchAsync(
            TrashOperationSnapshot operation, long? originalTrashOperationId, CancellationToken cancellationToken = default)
        {
            TreeReads.Add((operation, originalTrashOperationId));
            var batch = _batches.Count > 0 ? _batches.Dequeue() : new TrashTreeBatch([], [], null);
            return Task.FromResult(Result.Ok(new TrashTreeBatch(
                batch.Folders.Select(FolderTestData.Copy).ToArray(),
                batch.Files.Select(FileTestData.Copy).ToArray(),
                batch.NextCursor)));
        }

        public Task<Result> DeleteAsync(File file, CancellationToken cancellationToken = default)
        {
            if (harness.Session.IsTransactionActive || file.LifecycleStatus != ContentLifecycleStatus.Purging
                || harness.FileUpdates.Any(update =>
                    update.Entry.Id == file.Id && update.Entry.LifecycleStatus == ContentLifecycleStatus.Purged))
            {
                throw new InvalidOperationException(
                    "Object deletion needs a PURGING file, precedes the PURGED write and runs outside transactions.");
            }

            StorageDeletes.Add(file.Id);
            return Task.FromResult(DeleteFailure is { } failure ? Result.Fail(failure) : Result.Ok());
        }
    }
}
