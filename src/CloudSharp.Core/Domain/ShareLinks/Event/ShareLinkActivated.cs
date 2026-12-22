using CloudSharp.Core.Domain.Common.Event;

namespace CloudSharp.Core.Domain.ShareLinks.Event;

public sealed record ShareLinkActivated(
    Guid ShareLinkPublicId,
    long Version,
    Guid SpacePublicId,
    Guid MountPublicId,
    DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);
