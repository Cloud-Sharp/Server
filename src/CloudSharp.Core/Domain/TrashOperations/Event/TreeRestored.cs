using CloudSharp.Core.Domain.Common.Event;

namespace CloudSharp.Core.Domain.TrashOperations.Event;

public sealed record TreeRestored(
    Guid TrashOperationPublicId,
    Guid SpacePublicId,
    Guid MountPublicId,
    DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);
