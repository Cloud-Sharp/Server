using CloudSharp.Core.Domain.Common.Event;

namespace CloudSharp.Core.Domain.Users.Event;

[InternalOnly]
public sealed record UserDeleted(Guid UserPublicId, DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);
