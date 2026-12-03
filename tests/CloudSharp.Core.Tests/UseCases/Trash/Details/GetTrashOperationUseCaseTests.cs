using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Memberships;
using CloudSharp.Core.Domain.TrashOperations;
using CloudSharp.Core.UseCases.Trash.Details;
using CloudSharp.Core.UseCases.Trash.Dtos;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using static CloudSharp.Core.Tests.UseCases.Files.FileTestData;
using static CloudSharp.Core.Tests.UseCases.Folders.FolderTestData;

namespace CloudSharp.Core.Tests.UseCases.Trash.Details;

[TestFixture]
public class GetTrashOperationUseCaseTests
{
    [TestCase(ActorUserId, false)]
    [TestCase(90L, true)]
    [TestCase(null, true)]
    public async Task ExecuteAsync_ShouldReturnCurrentOperationForAuthorizedActor(long? requester, bool canManage)
    {
        // Arrange
        var space = TrashTestData.SpaceContext(canManage);
        var folder = Snapshot(101);
        var operation = TrashTestData.Operation(TrashTestData.Target(folder), folder.Folder.Id,
            TrashOperationType.Purge, TrashOperationStatus.Failed, requestedByUserId: requester) with
        {
            ProcessedCount = 4,
            Attempt = 2,
            LastErrorCode = ErrorCodes.Trash.StorageDeleteFailed,
        };
        var operations = new RecordingTrashOperations();
        operations.Seed(operation);
        var useCase = new GetTrashOperationUseCase(operations);

        // Act
        var result = await useCase.ExecuteAsync(new GetTrashOperationQuery(space, operation.PublicId));

        // Assert
        Assert.That(space.EffectivePermissions, Does.Not.Contain(SpacePermission.FilesWrite));
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value, Is.EqualTo(new TrashOperationDto(
            operation.PublicId, operation.OperationType, operation.Status, operation.Target, operation.ProcessedCount,
            operation.LastErrorCode, operation.CreatedAt, operation.UpdatedAt)));
        Assert.That(operations.Reads, Is.EqualTo(new[] { ((long?)space.SpaceId, operation.PublicId) }));
    }

    [TestCase(90L)]
    [TestCase(null)]
    public async Task ExecuteAsync_ShouldMaskAnOperationOwnedByAnotherActor(long? requester)
    {
        // Arrange
        var space = TrashTestData.SpaceContext();
        var file = StoredFile();
        var operation = TrashTestData.Operation(TrashTestData.Target(file), file.File.Id, requestedByUserId: requester);
        var operations = new RecordingTrashOperations();
        operations.Seed(operation);
        var useCase = new GetTrashOperationUseCase(operations);

        // Act
        var result = await useCase.ExecuteAsync(new GetTrashOperationQuery(space, operation.PublicId));

        // Assert
        AssertError(result, ErrorCodes.Common.ResourceNotFound);
        Assert.That(operations.Reads, Is.EqualTo(new[] { ((long?)space.SpaceId, operation.PublicId) }));
    }

    [Test]
    public async Task ExecuteAsync_ShouldMaskAnOperationInAnotherSpace()
    {
        // Arrange
        var space = TrashTestData.SpaceContext(canManageOperations: true);
        var folder = Snapshot(101);
        var operation = TrashTestData.Operation(TrashTestData.Target(folder), folder.Folder.Id) with
        {
            SpaceId = space.SpaceId + 1,
        };
        var operations = new RecordingTrashOperations();
        operations.Seed(operation);

        // Act
        var result = await new GetTrashOperationUseCase(operations)
            .ExecuteAsync(new GetTrashOperationQuery(space, operation.PublicId));

        // Assert
        AssertError(result, ErrorCodes.Common.ResourceNotFound);
        Assert.That(operations.Reads, Is.EqualTo(new[] { ((long?)space.SpaceId, operation.PublicId) }));
    }

    [Test]
    public async Task ExecuteAsync_ShouldRejectInvalidOperationIdWithoutReads()
    {
        // Arrange
        var operations = new RecordingTrashOperations();
        var query = new GetTrashOperationQuery(TrashTestData.SpaceContext(), Guid.Empty);

        // Act
        var result = await new GetTrashOperationUseCase(operations).ExecuteAsync(query);

        // Assert
        AssertValidationError(result, ErrorCodes.Trash.OperationPublicIdInvalid, nameof(query.OperationPublicId));
        Assert.That(operations.Reads, Is.Empty);
    }
}
