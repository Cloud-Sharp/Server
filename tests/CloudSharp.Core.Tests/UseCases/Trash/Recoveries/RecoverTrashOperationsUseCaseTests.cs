using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence.Trash;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.TrashOperations;
using CloudSharp.Core.UseCases.Trash.Recoveries;
using FluentResults;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using static CloudSharp.Core.Tests.UseCases.Folders.FolderTestData;

namespace CloudSharp.Core.Tests.UseCases.Trash.Recoveries;

[TestFixture]
public class RecoverTrashOperationsUseCaseTests
{
    [Test]
    public async Task ExecuteAsync_ShouldRetryDueFailureAndRedeliverStrandedWork()
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var folder = Snapshot(101);
        var due = TrashTestData.Operation(TrashTestData.Target(folder), folder.Folder.Id,
            TrashOperationType.Purge, TrashOperationStatus.Failed) with
        {
            Attempt = 2, ProcessedCount = 3, Cursor = "saved-position",
            LastErrorCode = ErrorCodes.Trash.StorageDeleteFailed, CompletedAt = Now.AddMinutes(-10),
        };
        var expired = due with
        {
            Id = 901, PublicId = PublicId(701), Status = TrashOperationStatus.Processing,
            WorkerId = "old-worker", LeaseExpiresAt = Now.AddSeconds(-1), CompletedAt = null,
        };
        var delayed = due with
        {
            Id = 902, PublicId = PublicId(702), Status = TrashOperationStatus.Pending, CompletedAt = null,
        };
        var exhausted = due with
        {
            Id = 903, PublicId = PublicId(703), LastErrorCode = ErrorCodes.Trash.RetryExhausted,
        };
        var reader = new MaintenanceReader(due, expired, delayed, exhausted);
        var useCase = UseCase(harness, reader);

        // Act
        var result = await useCase.ExecuteAsync(new());

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(reader.ReadTimes, Is.EqualTo(new[] { Now }));
        var update = harness.Operations.Updates.Single();
        Assert.That(update.Observed, Is.EqualTo(due));
        Assert.That(update.Change.Status, Is.EqualTo(TrashOperationStatus.Pending));
        Assert.That(update.Change.Attempt, Is.EqualTo(due.Attempt));
        Assert.That(update.Change.Cursor, Is.EqualTo(due.Cursor));
        Assert.That(update.Change.ProcessedCount, Is.EqualTo(due.ProcessedCount));
        Assert.That(update.Change.LastErrorCode, Is.EqualTo(due.LastErrorCode));
        Assert.That(harness.Effects.Events, Is.EquivalentTo(new[]
        {
            (TrashOperationEventKind.TrashOperationRequested, due.PublicId),
            (TrashOperationEventKind.TrashOperationRequested, expired.PublicId),
            (TrashOperationEventKind.TrashOperationRequested, delayed.PublicId),
        }));
        Assert.That(harness.UpdatedEntryIds, Is.Empty);
        Assert.That(harness.Transaction.RollbackCount, Is.Zero);
    }

    [Test]
    public async Task ExecuteAsync_ShouldSkipFailedCandidateAlreadyChangedByAnotherProcessor()
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var folder = Snapshot(101);
        var due = TrashTestData.Operation(TrashTestData.Target(folder), folder.Folder.Id,
            status: TrashOperationStatus.Failed) with { LastErrorCode = ErrorCodes.Trash.InvalidState };
        harness.Operations.AcceptUpdate = _ => false;
        var useCase = UseCase(harness, new MaintenanceReader(due));

        // Act
        var result = await useCase.ExecuteAsync(new());

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(harness.Operations.Updates.Single().Observed, Is.EqualTo(due));
        Assert.That(harness.Effects.Events, Is.Empty);
        Assert.That(harness.UnitOfWork.SaveChangesCallCount, Is.Zero);
    }

    private static RecoverTrashOperationsUseCase UseCase(TrashWriteHarness harness, MaintenanceReader reader) =>
        new(reader, harness.Operations, harness.Effects, harness.Effects, harness.UnitOfWork, harness.Transaction, harness.Clock);

    private sealed class MaintenanceReader(params TrashOperationSnapshot[] due) : ITrashMaintenanceReader
    {
        public List<DateTimeOffset> ReadTimes { get; } = [];

        public Task<Result<IReadOnlyList<TrashOperationSnapshot>>> ReadDueAsync(
            DateTimeOffset now, CancellationToken cancellationToken = default)
        {
            ReadTimes.Add(now);
            return Task.FromResult(Result.Ok<IReadOnlyList<TrashOperationSnapshot>>(due));
        }
    }
}
