using CloudSharp.Core.Messaging;

namespace CloudSharp.Core.Abstractions.Messaging;

/// <summary>위치는 Redis Stream ID다. 사용자별 알림 커서와 별개다.</summary>
public interface IRealtimeStream
{
    /// <summary>처음에는 현재 끝에서 시작한다. 일시 단절은 null, 기준점 유실은 Reset으로 알린다.</summary>
    Task<RealtimeBatch?> ReadAsync(string? after, CancellationToken cancellationToken);
}

public sealed record RealtimeBatch(string Position, bool Reset, IReadOnlyList<StreamEvent> Messages);
