using FluentResults;

namespace CloudSharp.Core.Abstractions.Messaging;

public enum ShareLinkEventKind
{
    ShareLinkCreated = 1,
    ShareLinkUpdated,
    ShareLinkDisabled,
    ShareLinkActivated,
    ShareLinkRevoked,
    ShareLinkExpired,
}

/// <summary>현재 트랜잭션에 공유 링크 Outbox 이벤트를 등록한다.</summary>
public interface IShareLinkEventWriter
{
    Task<Result> AddAsync(
        ShareLinkEventKind kind, Guid shareLinkPublicId, CancellationToken cancellationToken = default);
}
