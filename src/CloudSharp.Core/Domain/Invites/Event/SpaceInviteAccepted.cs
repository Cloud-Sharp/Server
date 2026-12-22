using CloudSharp.Core.Domain.Common.Event;

namespace CloudSharp.Core.Domain.Invites.Event;

public sealed record SpaceInviteAccepted(
    Guid SpaceInvitePublicId,
    long Version,
    Guid SpacePublicId,
    Guid InviterPublicId,
    DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);
