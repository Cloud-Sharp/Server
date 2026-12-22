using CloudSharp.Core.Domain.Common.Event;

namespace CloudSharp.Core.Domain.Users.Event;

[InternalOnly]
public sealed record UserPasswordChanged(Guid UserPublicId, DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);
