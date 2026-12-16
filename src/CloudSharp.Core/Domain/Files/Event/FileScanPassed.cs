using CloudSharp.Core.Domain.Common.Event;

namespace CloudSharp.Core.Domain.Files.Event;

public sealed record FileScanPassed(
    Guid FilePublicId,
    long Version,
    Guid SpacePublicId,
    Guid MountPublicId,
    DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);
