using CloudSharp.Core.Domain.Common.Event;

namespace CloudSharp.Core.Domain.Mcp.Event;

[InternalOnly]
public sealed record McpCredentialRevoked(Guid McpCredentialPublicId, DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);
