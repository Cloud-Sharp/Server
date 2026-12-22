using CloudSharp.Core.Domain.Common.Event;

namespace CloudSharp.Core.Abstractions.Messaging;

/// <summary>상태 전이 없이 다시 전달할 업무 이벤트를 현재 트랜잭션에 등록한다.</summary>
public interface IEventCollector
{
    void Add(IDomainEvent domainEvent);
}
