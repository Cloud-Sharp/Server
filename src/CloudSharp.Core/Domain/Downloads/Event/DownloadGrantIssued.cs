using CloudSharp.Core.Domain.Common.Event;

namespace CloudSharp.Core.Domain.Downloads.Event;

[InternalOnly]
public sealed record DownloadGrantIssued(Guid DownloadGrantPublicId, DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);
