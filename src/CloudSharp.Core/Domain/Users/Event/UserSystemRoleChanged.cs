using CloudSharp.Core.Domain.Common.Event;

namespace CloudSharp.Core.Domain.Users.Event;

[InternalOnly]
public sealed record UserSystemRoleChanged(Guid UserPublicId, DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);
