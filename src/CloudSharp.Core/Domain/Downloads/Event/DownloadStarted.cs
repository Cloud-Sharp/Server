using CloudSharp.Core.Domain.Common.Event;

namespace CloudSharp.Core.Domain.Downloads.Event;

[InternalOnly]
public sealed record DownloadStarted(Guid DownloadGrantPublicId, DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);
