namespace CloudSharp.Core.Domain.Common.Event;

/// <summary>
/// 도메인에 실제로 일어난 변경 하나를 기록한 불변 사실이다.
/// 새 Aggregate 생성과 성공한 상태 전이에서만 만들고, 발생 당시의 값만 담는다.
/// </summary>
public interface IDomainEvent
{
    /// <summary>
    /// 발생 하나를 식별하는 UUIDv7이다. 이벤트를 만들 때 한 번 발급하고 재발행해도 유지한다.
    /// </summary>
    Guid EventId { get; }

    /// <summary>
    /// 변경이 일어난 UTC 시각이다. 변경을 일으킨 행위에 전달된 <c>now</c>와 같다.
    /// </summary>
    DateTimeOffset OccurredAt { get; }
}
