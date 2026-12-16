using CloudSharp.Core.Domain.Common.Event;

namespace CloudSharp.Core.Domain.Downloads.Event;

[InternalOnly]
public sealed record DownloadCompleted(Guid DownloadGrantPublicId, DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);
