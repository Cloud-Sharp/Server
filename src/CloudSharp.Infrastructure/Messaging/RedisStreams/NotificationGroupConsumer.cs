using System.Text.Json;
using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Messaging;
using CloudSharp.Infrastructure.Notifications;
using CloudSharp.Infrastructure.Persistence.Entities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace CloudSharp.Infrastructure.Messaging.RedisStreams;

/// <summary>Worker 한 인스턴스가 순차 호출한다. 그룹의 커서와 API 화면 갱신 위치는 독립적이다.</summary>
public sealed class NotificationGroupConsumer(
    IConnectionMultiplexer redis, IServiceScopeFactory scopes, ILogger<NotificationGroupConsumer> logger)
    : INotificationConsumer
{
    public const string DeadLetters = "cloudsharp:events:dlq";
    private const string Stream = EventStreamCodec.Stream;
    private const string Group = Consumers.Notification;
    private readonly string _consumer = $"notification-{Guid.NewGuid():N}";
    private RedisValue _claimFrom = "0-0";
    private bool _initialized;

    public Task<int> ConsumeAsync(CancellationToken ct) => ReadAsync(true, ct);

    private async Task<int> ReadAsync(bool recoverGroup, CancellationToken ct)
    {
        var db = redis.GetDatabase();
        if (!_initialized)
        {
            try
            {
                await db.StreamCreateConsumerGroupAsync(Stream, Group, "0-0", createStream: true).WaitAsync(ct);
            }
            catch (RedisServerException e) when (e.Message.StartsWith("BUSYGROUP", StringComparison.Ordinal))
            {
                // 다른 인스턴스가 이미 생성했다.
            }
            _initialized = true;
        }

        try
        {
            var pending = await db.StreamAutoClaimAsync(Stream, Group, _consumer, 30_000, _claimFrom, count: 16)
                .WaitAsync(ct);
            _claimFrom = pending.NextStartId;
            if (pending.DeletedIds is { Length: > 0 })
            {
                logger.LogError("Notification group lost {Count} pending stream entries", pending.DeletedIds.Length);
            }
            var entries = pending.ClaimedEntries is { Length: > 0 } claimed
                ? claimed
                : await db.StreamReadGroupAsync(Stream, Group, _consumer, ">", count: 16).WaitAsync(ct);
            foreach (var entry in entries)
            {
                ct.ThrowIfCancellationRequested();
                await ProcessAsync(db, entry, ct);
                await db.StreamAcknowledgeAsync(Stream, Group, entry.Id).WaitAsync(ct);
            }
            return entries.Length;
        }
        catch (RedisServerException e) when (recoverGroup && e.Message.StartsWith("NOGROUP", StringComparison.Ordinal))
        {
            _initialized = false;
            _claimFrom = "0-0";
            return await ReadAsync(false, ct);
        }
    }

    private async Task ProcessAsync(IDatabase db, StreamEntry entry, CancellationToken ct)
    {
        // 미지원 payload도 원본 ID와 이벤트 이름만 읽을 수 있으면 같은 실행 이력에 격리한다.
        using var doc = JsonDocument.Parse(entry[EventStreamCodec.Field].ToString());
        var root = doc.RootElement;
        var name = root.GetProperty("eventType").GetString();
        if (name is null)
        {
            throw new InvalidDataException("Stream event type is missing.");
        }
        if (!EventCatalog.Routes.TryGetValue(name, out var route) || route.Group != Group)
        {
            return;
        }

        var eventId = root.GetProperty("eventId").GetGuid();
        if (eventId == Guid.Empty)
        {
            throw new InvalidDataException("Stream event ID is missing.");
        }

        await using var scope = scopes.CreateAsyncScope();
        var handler = scope.ServiceProvider.GetRequiredService<NotificationJob>();
        var delivery = new NotificationDelivery(eventId, name, entry.Id.ToString(), _consumer,
            EventStreamCodec.Decode(entry));
        var job = await handler.ExecuteAsync(delivery, ct);
        switch (job.Status)
        {
            case WorkerExecutionStatus.Succeeded:
            case WorkerExecutionStatus.Dead:
                return;
            case WorkerExecutionStatus.Failed:
                var failure = JsonSerializer.Serialize(new
                {
                    job.FailureId,
                    job.ConsumerGroup,
                    job.JobId,
                    job.SourceStreamId,
                    FailedAt = job.CompletedAt,
                    ErrorCode = job.LastErrorCode,
                    Event = root,
                }, JsonSerializerOptions.Web);
                var id = await db.StreamAddAsync(DeadLetters, "failure", failure).WaitAsync(ct);
                await handler.ConfirmDeadAsync(job, id.ToString(), ct);
                logger.LogError("Notification job {JobId} quarantined as {FailureId} ({Code})",
                    job.JobId, job.FailureId, job.LastErrorCode);
                return;
            default:
                throw new InvalidOperationException("Notification job not yet complete.");
        }
    }
}
