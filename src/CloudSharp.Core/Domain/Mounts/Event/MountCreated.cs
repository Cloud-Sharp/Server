using CloudSharp.Core.Domain.Common.Event;

namespace CloudSharp.Core.Domain.Mounts.Event;

public sealed record MountCreated(
    Guid MountPublicId,
    long Version,
    Guid SpacePublicId,
    DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);
