using CloudSharp.Core.Domain.Common.Event;

namespace CloudSharp.Core.Domain.Users.Event;

[InternalOnly]
public sealed record UserActivated(Guid UserPublicId, DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);
