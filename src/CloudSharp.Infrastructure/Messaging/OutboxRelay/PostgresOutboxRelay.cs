using System.Text.Json;
using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Messaging;
using CloudSharp.Infrastructure.Messaging.RedisStreams;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace CloudSharp.Infrastructure.Messaging.OutboxRelay;

internal sealed class PostgresOutboxRelay(
    AppDbContext db, IConnectionMultiplexer redis, ILogger<PostgresOutboxRelay> logger) : IOutboxRelay
{
    public async Task<int> PublishBatchAsync(CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is not null)
            throw new InvalidOperationException("The relay must run outside a business transaction.");

        // 한 SQL 문이 선점 트랜잭션 전체다. 결과를 모두 읽고 커밋한 뒤에만 Redis에 접근한다.
        var token = Guid.NewGuid().ToString("N");
        var rows = await db.OutboxEvents.FromSqlInterpolated($"""
            WITH candidates AS (
                SELECT id FROM outbox_events
                WHERE (status = 'PENDING' AND available_at <= now())
                   OR (status = 'PROCESSING' AND locked_until <= now())
                ORDER BY available_at, id
                LIMIT 32 FOR UPDATE SKIP LOCKED
            )
            UPDATE outbox_events AS e
            SET status = 'PROCESSING', locked_by = {token}, locked_until = now() + interval '30 seconds',
                attempts = e.attempts + 1
            FROM candidates
            WHERE e.id = candidates.id
            RETURNING e.*
            """).AsNoTracking().ToListAsync(cancellationToken);

        // UPDATE RETURNING은 선점 순서를 보장하지 않는다.
        var unavailable = false;
        foreach (var row in rows.OrderBy(e => e.AvailableAt).ThenBy(e => e.Id))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string encoded;
            try
            {
                encoded = Encode(row);
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException)
            {
                var dead = await Owned(row).ExecuteUpdateAsync(s => s
                    .SetProperty(e => e.Status, OutboxStatus.Dead)
                    .SetProperty(e => e.LastErrorCode, "OUTBOX_INVALID_EVENT")
                    .SetProperty(e => e.LockedBy, (string?)null)
                    .SetProperty(e => e.LockedUntil, (DateTimeOffset?)null), cancellationToken);
                if (dead == 1) logger.LogError("Outbox event {EventId} quarantined (OUTBOX_INVALID_EVENT)", row.EventId);
                continue;
            }

            string? acceptedId = null;
            if (!unavailable)
            {
                try
                {
                    var streamId = await redis.GetDatabase()
                        .StreamAddAsync(EventStreamCodec.Stream, EventStreamCodec.Field, encoded)
                        .WaitAsync(cancellationToken);
                    acceptedId = streamId.ToString();
                }
                catch (Exception ex) when (ex is RedisException or TimeoutException)
                {
                    unavailable = true;
                    logger.LogWarning("Redis publication deferred ({ErrorType})", ex.GetType().Name);
                }
            }

            // 결과 저장 도중의 DB 장애는 점유 만료로 복구한다.
            if (acceptedId is not null)
            {
                var published = await Owned(row).ExecuteUpdateAsync(s => s
                    .SetProperty(e => e.Status, OutboxStatus.Published)
                    .SetProperty(e => e.StreamMessageId, acceptedId)
                    .SetProperty(e => e.PublishedAt, e => DateTimeOffset.UtcNow)
                    .SetProperty(e => e.LastErrorCode, (string?)null)
                    .SetProperty(e => e.LockedBy, (string?)null)
                    .SetProperty(e => e.LockedUntil, (DateTimeOffset?)null), cancellationToken);
                if (published == 0) logger.LogWarning("Outbox lease lost after XADD for {EventId}", row.EventId);
                continue;
            }

            var seconds = Math.Min(60, 1 << Math.Clamp(row.Attempts - 1, 0, 6));
            var backoff = TimeSpan.FromSeconds(seconds + Random.Shared.NextDouble());
            await Owned(row).ExecuteUpdateAsync(s => s
                .SetProperty(e => e.Status, OutboxStatus.Pending)
                .SetProperty(e => e.LastErrorCode, "REDIS_UNAVAILABLE")
                .SetProperty(e => e.AvailableAt, e => DateTimeOffset.UtcNow + backoff)
                .SetProperty(e => e.LockedBy, (string?)null)
                .SetProperty(e => e.LockedUntil, (DateTimeOffset?)null), cancellationToken);
        }
        return rows.Count;
    }

    // 프로세스가 같아도 매 선점마다 다른 토큰을 발급한다. 만료된 점유자는 결과를 덮어쓸 수 없다.
    private IQueryable<OutboxEventEntity> Owned(OutboxEventEntity row) => db.OutboxEvents.Where(e =>
        e.Id == row.Id && e.Status == OutboxStatus.Processing && e.LockedBy == row.LockedBy
        && e.LockedUntil == row.LockedUntil && e.LockedUntil > DateTimeOffset.UtcNow);

    private static string Encode(OutboxEventEntity row) => EventStreamCodec.Encode(new StreamEvent(
        row.EventId, row.EventType, row.EventVersion, row.OccurredAt, row.AggregateType, row.AggregatePublicId,
        JsonSerializer.Deserialize<EventHeaders>(row.HeadersJson, EventStreamCodec.Options)
            ?? throw new InvalidDataException("Missing event headers."),
        JsonSerializer.Deserialize<EventPayload>(row.PayloadJson, EventStreamCodec.Options)
            ?? throw new InvalidDataException("Missing event payload.")));
}
