using CloudSharp.Core.Domain.Common.Event;

namespace CloudSharp.Core.Domain.Spaces.Event;

public sealed record SpaceOwnershipTransferred(
    Guid SpacePublicId,
    long Version,
    Guid PreviousOwnerPublicId,
    Guid NewOwnerPublicId,
    DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);
