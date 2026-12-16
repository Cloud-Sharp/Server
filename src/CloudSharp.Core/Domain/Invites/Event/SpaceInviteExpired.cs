using CloudSharp.Core.Domain.Common.Event;

namespace CloudSharp.Core.Domain.Invites.Event;

[InternalOnly]
public sealed record SpaceInviteExpired(Guid SpaceInvitePublicId, DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);
