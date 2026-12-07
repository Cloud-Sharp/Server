using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Abstractions.Persistence.Trash;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Folders;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.Domain.TrashOperations;
using CloudSharp.Core.UseCases.Trash.RetentionPurges;
using CloudSharp.TestSupport.Fakes;
using FluentResults;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using static CloudSharp.Core.Tests.UseCases.Folders.FolderTestData;

namespace CloudSharp.Core.Tests.UseCases.Trash.RetentionPurges;

[TestFixture]
public class PurgeExpiredTrashUseCaseTests
{
    private static readonly TimeSpan Retention = TimeSpan.FromDays(10);

    [Test]
    public async Task ExecuteAsync_ShouldQueueSystemPurgeInArchivedScope()
    {
        // Arrange
        var harness = new TrashWriteHarness { CurrentMountStatus = MountStatus.Archived };
        var spaces = new FakeSpaceRepository();
        spaces.Seed(Space(SpaceStatus.Archived));
        var root = ExpiredFolder(101);
        harness.SeedFolders(root);
        var retention = new RetentionReader(new TrashRetentionCandidate(SpaceId, MountId, TrashTestData.Target(root)));
        var useCase = UseCase(harness, spaces, retention);

        // Act
        var result = await useCase.ExecuteAsync(new());

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(retention.Cutoffs, Is.EqualTo(new[] { Now - Retention }));
        Assert.That(harness.Locks.Single().MountId, Is.EqualTo(MountId));
        Assert.That(harness.Locks.Single().Mode, Is.EqualTo(ContentTreeLockMode.Exclusive));

        var operation = harness.Operations.Adds.Single();
        Assert.That(operation.OperationType, Is.EqualTo(TrashOperationType.Purge));
        Assert.That(operation.Status, Is.EqualTo(TrashOperationStatus.Pending));
        Assert.That(operation.RequestedByUserId, Is.Null);
        Assert.That(operation.TargetEntryId, Is.EqualTo(root.Folder.Id));
        var update = harness.FolderUpdates.Single();
        Assert.That(update.Entry.Status, Is.EqualTo(ContentLifecycleStatus.Purging));
        Assert.That(update.Entry.TrashOperationId, Is.EqualTo(TrashTestData.NewOperationId));
        Assert.That(update.ExpectedVersion, Is.EqualTo(root.Folder.Version));
        Assert.That(harness.Effects.Events,
            Is.EqualTo(new[] { (TrashOperationEventKind.TrashOperationRequested, operation.PublicId) }));
        Assert.That(harness.Effects.Audits, Is.EqualTo(new[] { (operation.PublicId, (long?)null, (string?)null) }));
        Assert.That(harness.WritesAtSave, Is.EqualTo(new[] { (1, 0, 1, 1, 1) }));
        Assert.That(harness.Transaction.CommitCount, Is.EqualTo(1));
    }

    [Test]
    public async Task ExecuteAsync_ShouldSkipStaleCandidateAndContinueWithNextRoot()
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var spaces = new FakeSpaceRepository();
        spaces.Seed(Space());
        var restored = Snapshot(101);
        var expired = ExpiredFolder(102);
        harness.SeedFolders(restored);
        harness.SeedFolders(expired);
        var retention = new RetentionReader(
            new(SpaceId, MountId, TrashTestData.Target(restored)),
            new(SpaceId, MountId, TrashTestData.Target(expired)));
        var useCase = UseCase(harness, spaces, retention);

        // Act
        var result = await useCase.ExecuteAsync(new());

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(harness.Operations.Adds.Single().Target, Is.EqualTo(TrashTestData.Target(expired)));
        Assert.That(harness.UpdatedEntryIds, Is.EqualTo(new[] { expired.Folder.Id }));
        Assert.That(harness.UnitOfWork.SaveChangesCallCount, Is.EqualTo(1));
    }

    [TestCase(ContentLifecycleStatus.Trashing)]
    [TestCase(ContentLifecycleStatus.Restoring)]
    [TestCase(ContentLifecycleStatus.Purging)]
    public async Task ExecuteAsync_ShouldSkipRootUnderAnotherOperationAndContinueWithNextRoot(
        ContentLifecycleStatus ancestorStatus)
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var spaces = new FakeSpaceRepository();
        spaces.Seed(Space());
        var ancestor = Snapshot(100, status: ancestorStatus);
        var blocked = ExpiredFolder(101, parent: ancestor);
        var expired = ExpiredFolder(102);
        harness.SeedFolders(ancestor, blocked);
        harness.SeedFolders(expired);
        var retention = new RetentionReader(
            new(SpaceId, MountId, TrashTestData.Target(blocked)),
            new(SpaceId, MountId, TrashTestData.Target(expired)));
        var useCase = UseCase(harness, spaces, retention);

        // Act
        var result = await useCase.ExecuteAsync(new());

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(harness.Operations.Adds.Single().Target, Is.EqualTo(TrashTestData.Target(expired)));
        Assert.That(harness.UpdatedEntryIds, Is.EqualTo(new[] { expired.Folder.Id }));
        Assert.That(harness.UnitOfWork.SaveChangesCallCount, Is.EqualTo(1));
    }

    [Test]
    public async Task ExecuteAsync_ShouldKeepUnfinishedPurgeAndContinueWithNextRoot()
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var spaces = new FakeSpaceRepository();
        spaces.Seed(Space());
        var purging = ExpiredFolder(101, status: ContentLifecycleStatus.Purging);
        var expired = ExpiredFolder(102);
        harness.SeedFolders(purging);
        harness.SeedFolders(expired);
        harness.Operations.Seed(TrashTestData.Operation(TrashTestData.Target(purging), purging.Folder.Id,
            TrashOperationType.Purge));
        var retention = new RetentionReader(
            new(SpaceId, MountId, TrashTestData.Target(purging)),
            new(SpaceId, MountId, TrashTestData.Target(expired)));
        var useCase = UseCase(harness, spaces, retention);

        // Act
        var result = await useCase.ExecuteAsync(new());

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        var added = harness.Operations.Adds.Single();
        Assert.That(added.Target, Is.EqualTo(TrashTestData.Target(expired)));
        Assert.That(harness.Operations.Updates, Is.Empty);
        Assert.That(harness.UpdatedEntryIds, Is.EqualTo(new[] { expired.Folder.Id }));
        Assert.That(harness.Effects.Events,
            Is.EqualTo(new[] { (TrashOperationEventKind.TrashOperationRequested, added.PublicId) }));
        Assert.That(harness.UnitOfWork.SaveChangesCallCount, Is.EqualTo(1));
    }

    [Test]
    public async Task ExecuteAsync_ShouldPropagateRetentionScanFailureWithoutChanges()
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var retention = new RetentionReader { Failure = CommonError.DependencyUnavailable() };
        var useCase = UseCase(harness, new FakeSpaceRepository(), retention);

        // Act
        var result = await useCase.ExecuteAsync(new());

        // Assert
        AssertError(result, ErrorCodes.Common.DependencyUnavailable);
        harness.AssertNoDependencyCalls();
    }

    private static PurgeExpiredTrashUseCase UseCase(
        TrashWriteHarness harness, FakeSpaceRepository spaces, RetentionReader reader) => new(
            reader, spaces, harness, harness.Folders, harness.Files, harness.Ancestry,
            harness.Operations, harness.Operations, harness, harness, harness.Effects, harness.Effects,
            harness.UnitOfWork, harness.Transaction, harness.Clock, Retention);

    private static FolderReadSnapshot ExpiredFolder(
        long id,
        FolderReadSnapshot? parent = null,
        ContentLifecycleStatus status = ContentLifecycleStatus.Trashed)
    {
        var folder = Snapshot(id, status: status).Folder;
        var trashedAt = Now - Retention - TimeSpan.FromDays(1);
        return new FolderReadSnapshot(Folder.Reconstitute(
            folder.Id, folder.PublicId, folder.SpaceId, folder.MountId, parent?.Folder.Id, folder.CreatedByUserId,
            folder.Name, folder.NormalizedName, folder.Status, folder.TrashOperationId, folder.Version,
            trashedAt.AddDays(-1), trashedAt, trashedAt, null), parent?.Folder.PublicId);
    }

    private sealed class RetentionReader(params TrashRetentionCandidate[] candidates) : ITrashRetentionReader
    {
        public List<DateTimeOffset> Cutoffs { get; } = [];
        public IError? Failure { get; init; }

        public Task<Result<IReadOnlyList<TrashRetentionCandidate>>> ReadExpiredAsync(
            DateTimeOffset trashedAtCutoff, CancellationToken cancellationToken = default)
        {
            Cutoffs.Add(trashedAtCutoff);
            return Task.FromResult(Failure is { } failure
                ? Result.Fail<IReadOnlyList<TrashRetentionCandidate>>(failure)
                : Result.Ok<IReadOnlyList<TrashRetentionCandidate>>(candidates));
        }
    }
}
