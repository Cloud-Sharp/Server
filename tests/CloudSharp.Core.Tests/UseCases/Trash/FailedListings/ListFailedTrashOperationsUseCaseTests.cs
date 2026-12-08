using CloudSharp.Core.Abstractions.Persistence.Trash;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.TrashOperations;
using CloudSharp.Core.UseCases.Trash.Dtos;
using CloudSharp.Core.UseCases.Trash.FailedListings;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using static CloudSharp.Core.Tests.UseCases.Folders.FolderTestData;

namespace CloudSharp.Core.Tests.UseCases.Trash.FailedListings;

[TestFixture]
public class ListFailedTrashOperationsUseCaseTests
{
    [Test]
    public async Task ExecuteAsync_ShouldReturnFailedPageAcrossSpaces()
    {
        // Arrange
        var folder = Snapshot(102);
        var operation = TrashTestData.Operation(TrashTestData.Target(folder), folder.Folder.Id,
            TrashOperationType.Purge, TrashOperationStatus.Failed) with
        {
            Attempt = 3, LastErrorCode = ErrorCodes.Trash.RetryExhausted,
        };
        var other = operation with
        {
            Id = operation.Id + 1, PublicId = PublicId(202),
            SpaceId = operation.SpaceId + 1, MountId = operation.MountId + 1,
            Attempt = 1, LastErrorCode = ErrorCodes.Trash.StorageDeleteFailed,
            UpdatedAt = operation.UpdatedAt.AddMinutes(-1),
        };
        var operations = new RecordingTrashOperations
        {
            FailedPage = new(
            [
                new FailedTrashOperationReadItem(operation, PublicId(operation.SpaceId), PublicId(operation.MountId)),
                new FailedTrashOperationReadItem(other, PublicId(other.SpaceId), PublicId(other.MountId)),
            ], "next-position"),
        };
        var query = new ListFailedTrashOperationsQuery(TrashTestData.Admin(), "previous-position", 10);

        // Act
        var result = await new ListFailedTrashOperationsUseCase(operations).ExecuteAsync(query);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value.NextCursor, Is.EqualTo("next-position"));
        Assert.That(result.Value.Items, Is.EqualTo(new[]
        {
            new AdminTrashOperationDto(operation.PublicId, PublicId(operation.SpaceId), PublicId(operation.MountId),
                operation.OperationType, operation.Target, 3, ErrorCodes.Trash.RetryExhausted,
                operation.CreatedAt, operation.UpdatedAt),
            new AdminTrashOperationDto(other.PublicId, PublicId(other.SpaceId), PublicId(other.MountId),
                other.OperationType, other.Target, 1, ErrorCodes.Trash.StorageDeleteFailed,
                other.CreatedAt, other.UpdatedAt),
        }));
        Assert.That(operations.FailedPageReads, Is.EqualTo(new[] { (query.Cursor, query.Limit) }));
    }

    [Test]
    public async Task ExecuteAsync_ShouldRejectMissingAdminAndInvalidPageFieldsWithoutReads()
    {
        // Arrange
        var operations = new RecordingTrashOperations();
        var query = new ListFailedTrashOperationsQuery(null!, Cursor: "", Limit: 101);

        // Act
        var result = await new ListFailedTrashOperationsUseCase(operations).ExecuteAsync(query);

        // Assert
        AssertValidationError(result, ErrorCodes.Admin.AuthorizationContextRequired, nameof(query.Admin));
        AssertValidationError(result, ErrorCodes.Common.CursorInvalid, nameof(query.Cursor));
        AssertValidationError(result, ErrorCodes.Content.ListLimitInvalid, nameof(query.Limit));
        Assert.That(operations.FailedPageReads, Is.Empty);
    }
}
