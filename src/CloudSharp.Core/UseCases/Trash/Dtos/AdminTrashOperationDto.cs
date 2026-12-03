using CloudSharp.Core.Domain.TrashOperations;

namespace CloudSharp.Core.UseCases.Trash.Dtos;

public sealed record AdminTrashOperationDto(
    Guid OperationPublicId,
    Guid SpacePublicId,
    Guid MountPublicId,
    TrashOperationType OperationType,
    TrashTarget Target,
    int Attempt,
    string? LastErrorCode,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);
