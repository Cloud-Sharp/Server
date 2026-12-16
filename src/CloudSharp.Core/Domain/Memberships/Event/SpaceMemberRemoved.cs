using CloudSharp.Core.Domain.Common.Event;

namespace CloudSharp.Core.Domain.Memberships.Event;

public sealed record SpaceMemberRemoved(
    Guid SpaceMembershipPublicId,
    long Version,
    Guid SpacePublicId,
    Guid UserPublicId,
    DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);
