using CloudSharp.Core.Domain.Common.Event;

namespace CloudSharp.Core.Domain.TrashOperations.Event;

public sealed record TrashOperationFailed(
    Guid TrashOperationPublicId,
    Guid SpacePublicId,
    Guid MountPublicId,
    Guid? RequesterPublicId,
    string ErrorCode,
    DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);
