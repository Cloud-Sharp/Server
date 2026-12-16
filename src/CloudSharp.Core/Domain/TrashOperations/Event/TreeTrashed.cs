using CloudSharp.Core.Domain.Common.Event;

namespace CloudSharp.Core.Domain.TrashOperations.Event;

public sealed record TreeTrashed(
    Guid TrashOperationPublicId,
    Guid SpacePublicId,
    Guid MountPublicId,
    DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);
