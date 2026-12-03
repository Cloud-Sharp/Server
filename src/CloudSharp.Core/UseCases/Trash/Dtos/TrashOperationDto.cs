using CloudSharp.Core.Domain.TrashOperations;

namespace CloudSharp.Core.UseCases.Trash.Dtos;

public sealed record TrashOperationDto(
    Guid OperationPublicId,
    TrashOperationType OperationType,
    TrashOperationStatus Status,
    TrashTarget Target,
    long ProcessedCount,
    string? LastErrorCode,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);
