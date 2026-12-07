using CloudSharp.Core.Abstractions.Persistence.Trash;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.TrashOperations;
using FluentResults;
using NUnit.Framework;

namespace CloudSharp.Core.Tests.Domain.TrashOperations;

public sealed class TrashOperationTests
{
    private const string Worker = "worker-a";
    private const string NextWorker = "worker-b";

    private static readonly DateTimeOffset Now = new(2026, 11, 29, 0, 0, 0, TimeSpan.Zero);
    private static readonly TrashOperationTarget Target = new(
        3, TrashOperationTargetType.Folder, Guid.Parse("01977b63-0773-78cb-bc18-9bb4a1fc4001"));

    [TestCase(TrashOperationType.Trash, 4L)]
    [TestCase(TrashOperationType.Purge, null)]
    public void Create_ShouldStartPending(TrashOperationType type, long? requester)
    {
        // Act
        var result = TrashOperation.Create(1, 2, requester, type, Target, Now);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        var operation = result.Value;
        Assert.That(operation.Id, Is.Zero);
        Assert.That(operation.PublicId.Version, Is.EqualTo(7));
        Assert.That(operation.RootTarget, Is.EqualTo(Target));
        Assert.That(operation.RequestedByUserId, Is.EqualTo(requester));
        Assert.That(operation.OperationType, Is.EqualTo(type));
        Assert.That(operation.Status, Is.EqualTo(TrashOperationStatus.Pending));
        Assert.That(operation.Attempt, Is.Zero);
        Assert.That(operation.ProcessedCount, Is.Zero);
        Assert.That(operation.CreatedAt, Is.EqualTo(Now));
        Assert.That(operation.UpdatedAt, Is.EqualTo(Now));
    }

    [Test]
    public void Create_ShouldRejectInvalidTarget()
    {
        // Arrange
        var target = Target with { EntryId = 0 };

        // Act
        var result = TrashOperation.Create(1, 2, 4, TrashOperationType.Trash, target, Now);

        // Assert
        AssertError(result, ErrorCodes.Content.InvalidReference);
    }

    [Test]
    public void Start_ShouldRejectBlankWorkerId()
    {
        // Arrange
        var operation = PendingOperation();

        // Act
        var result = operation.Start(" ", Now.AddMinutes(5), Now);

        // Assert
        AssertError(result, ErrorCodes.Trash.WorkerIdInvalid);
        Assert.That(operation.Status, Is.EqualTo(TrashOperationStatus.Pending));
        Assert.That(operation.Attempt, Is.Zero);
    }

    [Test]
    public void Start_ShouldReclaimExpiredLeaseFromSavedProgress()
    {
        // Arrange
        var operation = ProcessingOperation();
        var expiry = Now.AddMinutes(6);
        Assert.That(operation.Advance(Worker, "position", 3, expiry, Now.AddMinutes(1)).IsSuccess, Is.True);

        // Act
        var result = operation.Start(NextWorker, expiry.AddMinutes(5), expiry);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(operation.Status, Is.EqualTo(TrashOperationStatus.Processing));
        Assert.That(operation.Attempt, Is.EqualTo(2));
        Assert.That(operation.WorkerId, Is.EqualTo(NextWorker));
        Assert.That(operation.StartedAt, Is.EqualTo(expiry));
        Assert.That(operation.LeaseExpiresAt, Is.EqualTo(expiry.AddMinutes(5)));
        Assert.That(operation.Cursor, Is.EqualTo("position"));
        Assert.That(operation.ProcessedCount, Is.EqualTo(3));
    }

    [Test]
    public void Start_ShouldKeepLiveLeaseWithItsOwner()
    {
        // Arrange
        var operation = ProcessingOperation();
        var before = TrashOperationSnapshot.FromDomain(operation);

        // Act
        var result = operation.Start(NextWorker, Now.AddMinutes(6), Now.AddMinutes(1));

        // Assert
        AssertError(result, ErrorCodes.Trash.InvalidState);
        Assert.That(TrashOperationSnapshot.FromDomain(operation), Is.EqualTo(before));
    }

    [TestCase(NextWorker, 2, 4L)]
    [TestCase(Worker, 6, 4L)]
    [TestCase(Worker, 2, 2L)]
    public void Advance_ShouldRejectInvalidProgressWithoutMutation(string workerId, int minutes, long processedCount)
    {
        // Arrange
        var operation = ProcessingOperation();
        Assert.That(operation.Advance(Worker, "position", 3, Now.AddMinutes(6), Now.AddMinutes(1)).IsSuccess, Is.True);
        var before = TrashOperationSnapshot.FromDomain(operation);

        // Act
        var result = operation.Advance(workerId, "next-position", processedCount, Now.AddMinutes(12), Now.AddMinutes(minutes));

        // Assert
        AssertError(result, ErrorCodes.Trash.InvalidState);
        Assert.That(TrashOperationSnapshot.FromDomain(operation), Is.EqualTo(before));
    }

    [Test]
    public void Retry_ShouldKeepProgressAndAttempts()
    {
        // Arrange
        var operation = FailedOperation(ErrorCodes.Trash.StorageDeleteFailed);

        // Act
        var result = operation.Retry(Now.AddMinutes(3));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(operation.Status, Is.EqualTo(TrashOperationStatus.Pending));
        Assert.That(operation.Attempt, Is.EqualTo(1));
        Assert.That(operation.Cursor, Is.EqualTo("position"));
        Assert.That(operation.ProcessedCount, Is.EqualTo(3));
        Assert.That(operation.LastErrorCode, Is.EqualTo(ErrorCodes.Trash.StorageDeleteFailed));
        Assert.That(operation.CompletedAt, Is.Null);
        Assert.That(operation.WorkerId, Is.Null);
        Assert.That(operation.LeaseExpiresAt, Is.Null);
        Assert.That(operation.UpdatedAt, Is.EqualTo(Now.AddMinutes(3)));
    }

    [Test]
    public void Retry_ShouldKeepExhaustedOperationFailed()
    {
        // Arrange
        var operation = FailedOperation(ErrorCodes.Trash.RetryExhausted);
        var before = TrashOperationSnapshot.FromDomain(operation);

        // Act
        var result = operation.Retry(Now.AddMinutes(3));

        // Assert
        AssertError(result, ErrorCodes.Trash.InvalidState);
        Assert.That(TrashOperationSnapshot.FromDomain(operation), Is.EqualTo(before));
    }

    [Test]
    public void Restart_ShouldResetAttemptsAndPreserveProgress()
    {
        // Arrange
        var operation = FailedOperation(ErrorCodes.Trash.RetryExhausted);

        // Act
        var result = operation.Restart(Now.AddMinutes(3));

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(operation.Status, Is.EqualTo(TrashOperationStatus.Pending));
        Assert.That(operation.Attempt, Is.Zero);
        Assert.That(operation.ProcessedCount, Is.EqualTo(3));
        Assert.That(operation.Cursor, Is.EqualTo("position"));
        Assert.That(operation.LastErrorCode, Is.EqualTo(ErrorCodes.Trash.RetryExhausted));
    }

    [Test]
    public void Complete_ShouldClearFailureAndReleaseLease()
    {
        // Arrange
        var operation = FailedOperation(ErrorCodes.Trash.StorageDeleteFailed);
        Assert.That(operation.Retry(Now.AddMinutes(3)).IsSuccess, Is.True);
        Assert.That(operation.Start(NextWorker, Now.AddMinutes(9), Now.AddMinutes(4)).IsSuccess, Is.True);
        var completedAt = Now.AddMinutes(5);

        // Act
        var result = operation.Complete(NextWorker, 4, completedAt);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(operation.Status, Is.EqualTo(TrashOperationStatus.Completed));
        Assert.That(operation.ProcessedCount, Is.EqualTo(4));
        Assert.That(operation.LastErrorCode, Is.Null);
        Assert.That(operation.WorkerId, Is.Null);
        Assert.That(operation.LeaseExpiresAt, Is.Null);
        Assert.That(operation.CompletedAt, Is.EqualTo(completedAt));
        Assert.That(operation.UpdatedAt, Is.EqualTo(completedAt));
    }

    [Test]
    public void Restart_ShouldKeepCompletedOperationTerminal()
    {
        // Arrange
        var operation = ProcessingOperation();
        Assert.That(operation.Complete(Worker, 1, Now.AddMinutes(1)).IsSuccess, Is.True);
        var before = TrashOperationSnapshot.FromDomain(operation);

        // Act
        var result = operation.Restart(Now.AddMinutes(2));

        // Assert
        AssertError(result, ErrorCodes.Trash.InvalidState);
        Assert.That(TrashOperationSnapshot.FromDomain(operation), Is.EqualTo(before));
    }

    [Test]
    public void ToDomain_ShouldRoundTripStoredOperation()
    {
        // Arrange
        var operation = ProcessingOperation();
        Assert.That(operation.Advance(Worker, "position", 3, Now.AddMinutes(7), Now.AddMinutes(1)).IsSuccess, Is.True);
        var stored = TrashOperationSnapshot.FromDomain(operation) with
        {
            Id = 42,
            LastErrorCode = ErrorCodes.Trash.StorageDeleteFailed,
        };

        // Act
        var restored = stored.ToDomain();

        // Assert
        Assert.That(restored.RootTarget, Is.EqualTo(Target));
        Assert.That(TrashOperationSnapshot.FromDomain(restored), Is.EqualTo(stored));
    }

    private static TrashOperation PendingOperation() =>
        TrashOperation.Create(1, 2, 4, TrashOperationType.Purge, Target, Now).Value;

    private static TrashOperation ProcessingOperation()
    {
        var operation = PendingOperation();
        Assert.That(operation.Start(Worker, Now.AddMinutes(5), Now).IsSuccess, Is.True);
        return operation;
    }

    private static TrashOperation FailedOperation(string code)
    {
        var operation = ProcessingOperation();
        Assert.That(operation.Advance(Worker, "position", 3, Now.AddMinutes(6), Now.AddMinutes(1)).IsSuccess, Is.True);
        Assert.That(operation.Fail(Worker, code, Now.AddMinutes(2)).IsSuccess, Is.True);
        return operation;
    }

    private static void AssertError(IResultBase result, string code)
    {
        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors.Single().Metadata[CloudSharpError.ErrorCodeMetadataKey], Is.EqualTo(code));
    }
}
