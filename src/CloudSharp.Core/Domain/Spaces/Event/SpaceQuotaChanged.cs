using CloudSharp.Core.Domain.Common.Event;

namespace CloudSharp.Core.Domain.Spaces.Event;

[InternalOnly]
public sealed record SpaceQuotaChanged(Guid SpacePublicId, DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);
