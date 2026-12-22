namespace CloudSharp.Core.Domain.Common.Event;

/// <summary>
/// 도메인 이벤트를 기록하는 Aggregate의 기반 클래스다. 이벤트를 발생시키는 도메인에만 상속한다.
/// 이벤트는 기록한 순서대로 보관하고, 커밋에 반영된 이벤트만 지운다.
/// </summary>
public abstract class AggregateRoot
{
    private readonly List<IDomainEvent> _domainEvents = [];

    /// <summary>
    /// 아직 커밋에 반영되지 않은 이벤트를 기록한 순서대로 돌려준다.
    /// 읽은 시점의 복사본이므로 그 뒤에 기록한 이벤트는 포함하지 않는다.
    /// </summary>
    public IReadOnlyList<IDomainEvent> DomainEvents => Array.AsReadOnly(_domainEvents.ToArray());

    /// <summary>
    /// 커밋에 반영된 이벤트를 지운다. EventId로 비교하며 목록에 없는 이벤트는 무시한다.
    /// 트랜잭션 커밋을 확인한 Infrastructure만 호출한다.
    /// </summary>
    /// <param name="committedEvents">이번 커밋에 저장된 이 Aggregate의 이벤트.</param>
    public void RemoveDomainEvents(IEnumerable<IDomainEvent> committedEvents)
    {
        ArgumentNullException.ThrowIfNull(committedEvents);

        var committedEventIds = committedEvents.Select(domainEvent => domainEvent.EventId).ToHashSet();
        _domainEvents.RemoveAll(domainEvent => committedEventIds.Contains(domainEvent.EventId));
    }

    /// <summary>
    /// 새 Aggregate 생성이나 성공한 상태 전이를 이벤트로 기록한다.
    /// 검증 실패, 같은 값으로의 변경, 멱등 성공과 <c>Reconstitute</c>에서는 호출하지 않는다.
    /// </summary>
    /// <param name="domainEvent">발생 당시의 값을 담은 이벤트.</param>
    protected void Raise(IDomainEvent domainEvent)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);
        _domainEvents.Add(domainEvent);
    }
}
