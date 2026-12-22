using CloudSharp.Core.Domain.Common.Event;

namespace CloudSharp.Core.Domain.Tags.Event;

public sealed record TagsMerged(
    Guid SourceTagPublicId,
    long Version,
    Guid SpacePublicId,
    Guid TargetTagPublicId,
    DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);
