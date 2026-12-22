using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text.Json;
using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.UseCases;
using CloudSharp.Core.UseCases.Workers.DeadLetterConfirmations;
using CloudSharp.Core.UseCases.Workers.Dtos;
using CloudSharp.Core.Workers;
using CloudSharp.Infrastructure.Messaging.DeadLetter;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace CloudSharp.Infrastructure.Messaging.RedisStreams;

/// <summary>한 그룹의 전용 루프가 사용한다. 그룹마다 인계 커서와 종료 유예를 따로 관리한다.</summary>
internal sealed class ConsumerGroupRunner(
    string group, WorkerJobGroupSettings options, IConnectionMultiplexer redis,
    IServiceScopeFactory scopes, ILogger<ConsumerGroupRunner> logger) : IConsumerGroupRunner
{
    private const string Stream = EventStreamCodec.Stream;
    private const int BatchSize = 16;
    private static readonly Meter Meter = new("CloudSharp.Workers");
    private static readonly Histogram<double> Duration = Meter.CreateHistogram<double>("worker.delivery.duration", "s");
    private readonly string _consumer = $"{group}-{Guid.NewGuid():N}";
    private readonly AlertWindow _alerts = new();
    private RedisValue _claimFrom = "0-0";
    private bool _initialized;

    public string ConsumerGroup => group;

    public async Task<int> ConsumeAsync(CancellationToken stoppingToken)
    {
        var db = redis.GetDatabase();
        for (var attempt = 0; ; attempt++)
        {
            stoppingToken.ThrowIfCancellationRequested();
            if (!_initialized) await CreateGroupAsync(db, stoppingToken);

            try
            {
                stoppingToken.ThrowIfCancellationRequested();
                var pending = await db.StreamAutoClaimAsync(Stream, group, _consumer,
                    (long)options.ClaimIdle.TotalMilliseconds, _claimFrom, count: BatchSize).WaitAsync(stoppingToken);
                _claimFrom = pending.NextStartId;
                foreach (var id in pending.DeletedIds ?? [])
                    logger.LogError("Pending entry deleted in {ConsumerGroup} at {StreamId}", group, id);

                var interrupted = await ProcessBatchAsync(db, pending.ClaimedEntries, stoppingToken);
                // 인계할 항목이 계속 쌓여도 신규 메시지에 처리 기회를 준다.
                stoppingToken.ThrowIfCancellationRequested();
                var fresh = await db.StreamReadGroupAsync(Stream, group, _consumer, ">", count: BatchSize)
                    .WaitAsync(stoppingToken);
                interrupted |= await ProcessBatchAsync(db, fresh, stoppingToken);
                if (interrupted) throw new InvalidOperationException("One or more deliveries were interrupted.");

                return pending.ClaimedEntries.Length + fresh.Length;
            }
            catch (RedisServerException ex) when (ex.Message.StartsWith("NOGROUP", StringComparison.Ordinal))
            {
                _initialized = false;
                _claimFrom = "0-0";
                if (attempt != 0) throw;
            }
        }
    }

    private async Task CreateGroupAsync(IDatabase db, CancellationToken ct)
    {
        try
        {
            await db.StreamCreateConsumerGroupAsync(Stream, group, "0-0", createStream: true).WaitAsync(ct);
        }
        catch (RedisServerException ex) when (ex.Message.StartsWith("BUSYGROUP", StringComparison.Ordinal))
        {
            // 이미 존재하는 그룹의 시작 위치는 변경하지 않는다.
        }
        _initialized = true;
    }

    private async Task<bool> ProcessBatchAsync(IDatabase db, StreamEntry[] entries, CancellationToken stopping)
    {
        var interrupted = false;
        foreach (var entry in entries)
        {
            stopping.ThrowIfCancellationRequested();
            using var grace = new CancellationTokenSource();
            using var registration = stopping.Register(() => grace.CancelAfter(options.ShutdownGrace));
            var started = Stopwatch.GetTimestamp();
            var outcome = "Interrupted";
            try
            {
                outcome = await ProcessAsync(db, entry, grace.Token);
                interrupted |= outcome is nameof(JobHoldReason.DependencyUnavailable) or nameof(JobHoldReason.Timeout);
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested)
            {
                stopping.ThrowIfCancellationRequested();
            }
            catch (Exception ex)
            {
                interrupted = true;
                logger.LogError("Delivery interrupted in {ConsumerGroup} at {StreamId} ({ErrorType})",
                    group, entry.Id, ex.GetType().Name);
            }
            finally
            {
                Duration.Record(Stopwatch.GetElapsedTime(started).TotalSeconds,
                    new("consumer_group", group), new("outcome", outcome));
            }
        }
        return interrupted;
    }

    private async Task<string> ProcessAsync(IDatabase db, StreamEntry entry, CancellationToken ct)
    {
        using var document = Parse(entry);
        var root = document?.RootElement ?? default;
        var isObject = root.ValueKind == JsonValueKind.Object;
        Guid? eventId = isObject && root.TryGetProperty("eventId", out var id)
            && id.ValueKind == JsonValueKind.String && id.TryGetGuid(out var parsed) ? parsed : null;
        var eventType = isObject && root.TryGetProperty("eventType", out var type)
            && type.ValueKind == JsonValueKind.String ? type.GetString() : null;
        var received = new ReceivedJobMessage(group, _consumer, entry.Id.ToString(),
            eventId, eventType, isObject ? EventStreamCodec.Decode(root) : null);

        await using var scope = scopes.CreateAsyncScope();
        var pipeline = scope.ServiceProvider.GetRequiredService<IWorkerJobPipeline>();
        var result = await pipeline.ExecuteAsync(received, ct);
        if (result.IsFailed)
        {
            logger.LogDebug("Worker execution failed in {ConsumerGroup} at {StreamId} ({ErrorCodes})",
                group, entry.Id, result.Errors.Select(error =>
                    error.Metadata.GetValueOrDefault(CloudSharpError.ErrorCodeMetadataKey)).ToArray());
            throw new InvalidOperationException("Worker execution was not confirmed.");
        }

        string outcome;
        switch (result.Value)
        {
            case WorkerJobResult.Hold hold:
                if (hold.Reason is JobHoldReason.Uncataloged or JobHoldReason.Unidentifiable
                    && _alerts.ShouldReport(hold.Reason == JobHoldReason.Uncataloged ? eventType! : string.Empty))
                    logger.LogError("Delivery held in {ConsumerGroup} at {StreamId} for {EventId} ({Reason})",
                        group, entry.Id, eventId, hold.Reason);
                else
                    logger.LogDebug("Delivery held in {ConsumerGroup} for {EventId} ({Reason})",
                        group, eventId, hold.Reason);
                return hold.Reason.ToString();

            case WorkerJobResult.WriteDeadLetter(var failure):
                if (_alerts.ShouldReport($"failure/{failure.FailureId:N}"))
                    logger.LogError("Quarantining {ConsumerGroup} event {EventId}, job {JobId}, failure {FailureId} ({ErrorCode})",
                        group, eventId, failure.JobId, failure.FailureId, failure.ErrorCode);
                var dlqId = await DeadLetterWriter.WriteAsync(db, failure, root, ct);
                var confirm = scope.ServiceProvider
                    .GetRequiredService<IUseCase<ConfirmJobDeadLetterCommand, ConfirmJobDeadLetterResultDto>>();
                var confirmed = await confirm.ExecuteAsync(new(failure.Key, failure.JobId,
                    failure.Attempt, failure.FailureId, dlqId), ct);
                if (confirmed.IsFailed || confirmed.Value != ConfirmJobDeadLetterResultDto.Ack)
                    throw new InvalidOperationException("Dead-letter delivery was not confirmed.");
                outcome = "Dead";
                break;

            case WorkerJobResult.Ack ack:
                if (ack.Notice is { } notice)
                {
                    var level = notice.Level switch
                    {
                        JobNoticeLevel.Error => LogLevel.Error,
                        JobNoticeLevel.Warning => LogLevel.Warning,
                        _ => LogLevel.Information,
                    };
                    logger.Log(level, "Worker notice in {ConsumerGroup} for {EventId} ({Code}, {Cause})",
                        group, eventId, notice.Code, notice.Cause);
                }
                outcome = ack.Reason.ToString();
                break;

            default:
                throw new InvalidOperationException("Unknown worker disposition.");
        }

        ct.ThrowIfCancellationRequested();
        await db.StreamAcknowledgeAsync(Stream, group, entry.Id).WaitAsync(ct);
        logger.LogDebug("Acknowledged {ConsumerGroup} at {StreamId} for {EventId} ({Outcome})",
            group, entry.Id, eventId, outcome);
        return outcome;
    }

    private static JsonDocument? Parse(StreamEntry entry)
    {
        var raw = entry[EventStreamCodec.Field];
        if (raw.IsNullOrEmpty) return null;
        try { return JsonDocument.Parse(raw.ToString()); }
        catch (JsonException) { return null; }
    }
}
