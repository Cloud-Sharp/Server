using CloudSharp.Core.Domain.Common.Event;

namespace CloudSharp.Core.Domain.Sessions.Event;

[InternalOnly]
public sealed record UserLoggedIn(Guid UserPublicId, DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);
