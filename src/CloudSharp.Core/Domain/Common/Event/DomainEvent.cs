namespace CloudSharp.Core.Domain.Common.Event;

/// <summary>
/// 업무별 도메인 이벤트의 기반 record다. 생성할 때 발생 시각으로 UUIDv7 <see cref="EventId"/>를 한 번 발급한다.
/// 하위 이벤트는 sealed record로 작성하고, 발생 시각 매개변수를 <c>OccurredAt</c>으로 이름 지어 이 생성자에 넘긴다.
/// </summary>
/// <remarks>
/// 생성자를 호출할 때마다 새로운 발생으로 본다. <c>with</c> 식은 <see cref="EventId"/>를 그대로 복사하므로 새 발생을 만들 때 쓰지 않는다.
/// <see cref="EventId"/>와 <see cref="OccurredAt"/>은 <c>with</c> 식으로도 바꿀 수 없다.
/// 같은 밀리초에 만든 이벤트의 EventId 정렬은 발생 순서와 무관하므로 순서는 기록한 순서로 판단한다.
/// </remarks>
public abstract record DomainEvent : IDomainEvent
{
    /// <param name="occurredAt">변경을 일으킨 행위에 전달된 UTC 시각.</param>
    /// <exception cref="ArgumentException"><paramref name="occurredAt"/>의 offset이 0이 아니다.</exception>
    protected DomainEvent(DateTimeOffset occurredAt)
    {
        if (occurredAt.Offset != TimeSpan.Zero)
        {
            throw new ArgumentException("Domain event occurrence time must be UTC.", nameof(occurredAt));
        }

        EventId = Guid.CreateVersion7(occurredAt);
        OccurredAt = occurredAt;
    }

    /// <inheritdoc />
    public Guid EventId { get; }

    /// <inheritdoc />
    public DateTimeOffset OccurredAt { get; }
}
