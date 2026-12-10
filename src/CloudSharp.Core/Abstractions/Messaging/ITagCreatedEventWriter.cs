using FluentResults;

namespace CloudSharp.Core.Abstractions.Messaging;

/// <summary>새 Tag의 TagCreated를 현재 업무 트랜잭션의 Outbox에 등록한다. 자동 태그로 시스템이 만든 Tag도 같은 이벤트를 쓴다.</summary>
public interface ITagCreatedEventWriter
{
    Task<Result> AddAsync(Guid tagPublicId, CancellationToken cancellationToken = default);
}
