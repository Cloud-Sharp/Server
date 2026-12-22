using CloudSharp.Core.Domain.Common.Event;

namespace CloudSharp.Core.Domain.Spaces.Event;

public sealed record SpaceDeletionStarted(
    Guid SpacePublicId,
    long Version,
    DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);
