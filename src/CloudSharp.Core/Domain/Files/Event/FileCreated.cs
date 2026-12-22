using CloudSharp.Core.Domain.Common.Event;

namespace CloudSharp.Core.Domain.Files.Event;

public sealed record FileCreated(
    Guid FilePublicId,
    long Version,
    Guid SpacePublicId,
    Guid MountPublicId,
    DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);
