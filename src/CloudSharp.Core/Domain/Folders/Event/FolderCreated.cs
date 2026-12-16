using CloudSharp.Core.Domain.Common.Event;

namespace CloudSharp.Core.Domain.Folders.Event;

public sealed record FolderCreated(
    Guid FolderPublicId,
    long Version,
    Guid SpacePublicId,
    Guid MountPublicId,
    DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);
