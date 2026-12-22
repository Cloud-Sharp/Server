using CloudSharp.Core.Domain.Common.Event;

namespace CloudSharp.Core.Domain.Sessions.Event;

[InternalOnly]
public sealed record UserSessionsRevoked(Guid UserPublicId, DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);
