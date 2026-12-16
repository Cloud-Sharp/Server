using CloudSharp.Core.Domain.Common.Event;

namespace CloudSharp.Core.Domain.TrashOperations.Event;

public sealed record TreePurged(
    Guid TrashOperationPublicId,
    Guid SpacePublicId,
    Guid MountPublicId,
    Guid? RequesterPublicId,
    DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);
