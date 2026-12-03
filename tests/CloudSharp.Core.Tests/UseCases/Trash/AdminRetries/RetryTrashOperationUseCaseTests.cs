using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.TrashOperations;
using CloudSharp.Core.UseCases.Trash.AdminRetries;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using static CloudSharp.Core.Tests.UseCases.Folders.FolderTestData;

namespace CloudSharp.Core.Tests.UseCases.Trash.AdminRetries;

[TestFixture]
public class RetryTrashOperationUseCaseTests
{
    [Test]
    public async Task ExecuteAsync_ShouldRestartFailedOperationAndRecordReason()
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var folder = Snapshot(101);
        var failed = TrashTestData.Operation(TrashTestData.Target(folder), folder.Folder.Id,
            TrashOperationType.Purge, TrashOperationStatus.Failed) with
        {
            Attempt = 5, ProcessedCount = 3, Cursor = "saved-position", LastErrorCode = ErrorCodes.Trash.RetryExhausted,
        };
        harness.Operations.Seed(failed);
        var command = new RetryTrashOperationCommand(TrashTestData.Admin(), failed.PublicId, "Fixed storage access");

        // Act
        var result = await harness.Retry.ExecuteAsync(command);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value.OperationPublicId, Is.EqualTo(failed.PublicId));
        Assert.That(result.Value.Status, Is.EqualTo(TrashOperationStatus.Pending));
        Assert.That(result.Value.LastErrorCode, Is.EqualTo(failed.LastErrorCode));
        Assert.That(result.Value.UpdatedAt, Is.EqualTo(Now));
        Assert.That(harness.Operations.Reads, Is.EqualTo(new[] { ((long?)null, failed.PublicId) }));

        var update = harness.Operations.Updates.Single();
        Assert.That(update.Observed, Is.EqualTo(failed));
        Assert.That(update.Change.Attempt, Is.Zero);
        Assert.That(update.Change.Status, Is.EqualTo(TrashOperationStatus.Pending));
        Assert.That(update.Change.ProcessedCount, Is.EqualTo(failed.ProcessedCount));
        Assert.That(update.Change.Cursor, Is.EqualTo(failed.Cursor));
        Assert.That(harness.Effects.Events,
            Is.EqualTo(new[] { (TrashOperationEventKind.TrashOperationRequested, failed.PublicId) }));
        Assert.That(harness.Effects.Audits,
            Is.EqualTo(new[] { (failed.PublicId, (long?)command.Admin.Actor.UserId, command.Reason) }));
        Assert.That(harness.WritesAtSave, Is.EqualTo(new[] { (0, 1, 0, 1, 1) }));
        Assert.That(harness.Transaction.CommitCount, Is.EqualTo(1));
    }

    [TestCase(TrashOperationStatus.Pending)]
    [TestCase(TrashOperationStatus.Processing)]
    [TestCase(TrashOperationStatus.Completed)]
    public async Task ExecuteAsync_ShouldRejectOperationOutsideFailedState(TrashOperationStatus status)
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var folder = Snapshot(101);
        var operation = TrashTestData.Operation(TrashTestData.Target(folder), folder.Folder.Id, status: status);
        harness.Operations.Seed(operation);
        var command = new RetryTrashOperationCommand(TrashTestData.Admin(), operation.PublicId, "Restart");

        // Act
        var result = await harness.Retry.ExecuteAsync(command);

        // Assert
        AssertError(result, ErrorCodes.Trash.InvalidState);
        harness.AssertNoWrites();
    }

    [Test]
    public async Task ExecuteAsync_ShouldReturnNotFoundForMissingOperation()
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var command = new RetryTrashOperationCommand(TrashTestData.Admin(), PublicId(901), "Restart");

        // Act
        var result = await harness.Retry.ExecuteAsync(command);

        // Assert
        AssertError(result, ErrorCodes.Common.ResourceNotFound);
        harness.AssertNoWrites();
    }

    [Test]
    public async Task ExecuteAsync_ShouldRollBackWhenAnotherWorkerAlreadyRestartedOperation()
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var folder = Snapshot(101);
        var failed = TrashTestData.Operation(TrashTestData.Target(folder), folder.Folder.Id,
            status: TrashOperationStatus.Failed);
        harness.Operations.Seed(failed);
        harness.Operations.AcceptUpdate = _ => false;
        var command = new RetryTrashOperationCommand(TrashTestData.Admin(), failed.PublicId, "Restart");

        // Act
        var result = await harness.Retry.ExecuteAsync(command);

        // Assert
        AssertError(result, ErrorCodes.Trash.InvalidState);
        Assert.That(harness.Operations.Updates.Single().Observed, Is.EqualTo(failed));
        Assert.That(harness.Effects.Events, Is.Empty);
        Assert.That(harness.Effects.Audits, Is.Empty);
        Assert.That(harness.UnitOfWork.SaveChangesCallCount, Is.Zero);
        Assert.That(harness.Transaction.CommitCount, Is.Zero);
        Assert.That(harness.Transaction.RollbackCount, Is.EqualTo(1));
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase(" ")]
    public async Task ExecuteAsync_ShouldRejectMissingReasonWithoutDependencyCalls(string? reason)
    {
        // Arrange
        var harness = new TrashWriteHarness();
        var command = new RetryTrashOperationCommand(TrashTestData.Admin(), PublicId(901), reason!);

        // Act
        var result = await harness.Retry.ExecuteAsync(command);

        // Assert
        AssertValidationError(result, ErrorCodes.Admin.ReasonRequired, nameof(command.Reason));
        harness.AssertNoDependencyCalls();
    }
}
