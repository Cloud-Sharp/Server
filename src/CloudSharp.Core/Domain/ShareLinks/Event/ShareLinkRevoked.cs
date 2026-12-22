using CloudSharp.Core.Domain.Common.Event;

namespace CloudSharp.Core.Domain.ShareLinks.Event;

public sealed record ShareLinkRevoked(
    Guid ShareLinkPublicId,
    long Version,
    Guid SpacePublicId,
    Guid MountPublicId,
    ShareLinkRevocationReason Reason,
    DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);
