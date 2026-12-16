using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Messaging;
using StackExchange.Redis;

namespace CloudSharp.Infrastructure.Messaging.RedisStreams;

/// <summary>공용 multiplexer에서 비차단 XREAD를 쓴다. 그룹, pending, ACK를 만들지 않는다.</summary>
internal sealed class RedisRealtimeStream(IConnectionMultiplexer redis) : IRealtimeStream
{
    public async Task<RealtimeBatch?> ReadAsync(string? after, CancellationToken cancellationToken)
    {
        const string key = EventStreamCodec.Stream;
        try
        {
            var db = redis.GetDatabase();
            if (after is null)
            {
                return new RealtimeBatch(await TailAsync(db, cancellationToken), false, []);
            }

            var entries = await db.StreamReadAsync(key, after, count: 128).WaitAsync(cancellationToken);
            // 읽기와 재연결 사이에 trim, 키 교체 또는 백업 복원이 있었는지 확인한다.
            if (after != "0-0" && (await db.StreamRangeAsync(key, after, after, count: 1)
                    .WaitAsync(cancellationToken)).Length == 0)
            {
                return new RealtimeBatch(await TailAsync(db, cancellationToken), true, []);
            }

            var messages = new List<StreamEvent>();
            var reset = false;
            foreach (var entry in entries)
            {
                var message = EventStreamCodec.Decode(entry);
                if (message?.EventType is null)
                {
                    reset = true;
                    continue;
                }
                if (!EventCatalog.Routes.TryGetValue(message.EventType, out var route)
                    || route.Screen == ScreenUpdate.None)
                {
                    continue;
                }
                if (!EventCatalog.IsValid(message, route))
                {
                    reset = true;
                    continue;
                }
                messages.Add(message);
            }
            return new RealtimeBatch(entries.Length == 0 ? after : entries[^1].Id.ToString(), reset, messages);
        }
        catch (Exception ex) when (ex is RedisConnectionException or RedisTimeoutException)
        {
            return null;
        }
    }

    private static async Task<string> TailAsync(IDatabase db, CancellationToken ct)
    {
        var tail = await db.StreamRangeAsync(EventStreamCodec.Stream, count: 1, messageOrder: Order.Descending)
            .WaitAsync(ct);
        return tail.Length == 0 ? "0-0" : tail[0].Id.ToString();
    }
}
