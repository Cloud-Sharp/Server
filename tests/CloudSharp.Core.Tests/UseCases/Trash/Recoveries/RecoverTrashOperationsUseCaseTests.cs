using CloudSharp.Core.Domain.TrashOperations.Event;
using CloudSharp.Core.Abstractions.Persistence.Trash;
using CloudSharp.Core.Abstractions.Persistence.Workers;
using CloudSharp.Core.Domain.Workers;
using CloudSharp.Core.Messaging;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.TrashOperations;
using CloudSharp.Core.Tests.UseCases.Workers;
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
            (typeof(TrashOperationRequested), due.PublicId),
            (typeof(TrashOperationRequested), expired.PublicId),
            (typeof(TrashOperationRequested), delayed.PublicId),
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

    [TestCase(JobPublicationStatus.Pending, null, 0)]
    [TestCase(JobPublicationStatus.Dead, null, 0)]
    [TestCase(JobPublicationStatus.Published, JobExecutionStatus.Dead, 0)]
    [TestCase(JobPublicationStatus.Published, JobExecutionStatus.Failed, 0)]
    [TestCase(JobPublicationStatus.Published, JobExecutionStatus.Processing, 0)]
    [TestCase(JobPublicationStatus.Published, null, 1)]
    public async Task ExecuteAsync_ShouldPreserveUnresolvedDelivery(
        JobPublicationStatus publication, JobExecutionStatus? status, int alertCount)
    {
        var harness = new TrashWriteHarness();
        var candidate = TrashTestData.Operation(TrashTestData.Target(Snapshot(101)), 101,
            status: TrashOperationStatus.Failed) with { LastErrorCode = ErrorCodes.Trash.StorageDeleteFailed };
        var reader = new MaintenanceReader(candidate);
        reader.Deliveries.Snapshot = (type, _) => new(PublicId(800), type, 1, null, publication,
            Now.AddMinutes(-2), Now, status is null ? [] : [new(Consumers.Trash, status.Value, null)]);

        var result = await UseCase(harness, reader).ExecuteAsync(new());

        Assert.That(result.IsSuccess, Is.True);
        Assert.That(reader.Deliveries.Reads, Is.EqualTo(new[] { ("TrashOperationRequested", candidate.PublicId) }));
        Assert.That(reader.Deliveries.Alerts, Has.Count.EqualTo(alertCount));
        Assert.That(harness.Operations.Updates, Is.Empty);
        Assert.That(harness.Effects.Events, Is.Empty);
        Assert.That(harness.UnitOfWork.SaveChangesCallCount, Is.Zero);
    }

    [Test]
    public async Task ExecuteAsync_ShouldRollBackOnDeliveryReadFailure()
    {
        var harness = new TrashWriteHarness();
        var reader = new MaintenanceReader(TrashTestData.Operation(TrashTestData.Target(Snapshot(101)), 101));
        reader.Deliveries.Error = CommonError.DependencyUnavailable();
        var result = await UseCase(harness, reader).ExecuteAsync(new());
        Assert.That(result.Errors.Single(), Is.SameAs(reader.Deliveries.Error));
        Assert.That(harness.Transaction.RollbackCount, Is.EqualTo(1));
        Assert.That(harness.Effects.Events, Is.Empty);
    }

    private static RecoverTrashOperationsUseCase UseCase(TrashWriteHarness harness, MaintenanceReader reader) =>
        new(reader, harness.Operations, harness.Effects, harness.UnitOfWork, harness.Transaction, harness.Clock,
            reader.Deliveries.Guard, new TrashRecoverySettings());

    private sealed class MaintenanceReader(params TrashOperationSnapshot[] due) : ITrashMaintenanceReader
    {
        public List<DateTimeOffset> ReadTimes { get; } = [];
        public RecordingDeliveries Deliveries { get; } = new();

        public Task<Result<TrashOperationSnapshot?>> ReadForUpdateAsync(
            Guid operationPublicId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Ok(due.SingleOrDefault(x => x.PublicId == operationPublicId)));

        public Task<Result<IReadOnlyList<TrashOperationSnapshot>>> ReadDueAsync(
            DateTimeOffset now, CancellationToken cancellationToken = default)
        {
            ReadTimes.Add(now);
            return Task.FromResult(Result.Ok<IReadOnlyList<TrashOperationSnapshot>>(due));
        }
    }
}
