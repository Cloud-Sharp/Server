using CloudSharp.Core.Domain.Common.Event;

namespace CloudSharp.Core.Domain.TrashOperations.Event;

public sealed record TrashOperationRequested(
    Guid TrashOperationPublicId,
    DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);
