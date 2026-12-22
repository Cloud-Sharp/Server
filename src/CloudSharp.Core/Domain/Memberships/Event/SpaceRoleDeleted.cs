using CloudSharp.Core.Domain.Common.Event;

namespace CloudSharp.Core.Domain.Memberships.Event;

public sealed record SpaceRoleDeleted(
    Guid SpaceRolePublicId,
    long Version,
    Guid SpacePublicId,
    DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);
