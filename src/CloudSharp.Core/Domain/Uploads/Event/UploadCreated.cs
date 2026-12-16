using CloudSharp.Core.Domain.Common.Event;

namespace CloudSharp.Core.Domain.Uploads.Event;

[InternalOnly]
public sealed record UploadCreated(Guid UploadPublicId, DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);
