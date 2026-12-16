using CloudSharp.Core.Domain.Common.Event;

namespace CloudSharp.Core.Domain.Tags.Event;

public sealed record TagUpdated(
    Guid TagPublicId,
    long Version,
    Guid SpacePublicId,
    DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);
