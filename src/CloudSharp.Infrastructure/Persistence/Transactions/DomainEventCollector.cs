using System.Diagnostics;
using System.Text.Json;
using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Domain.Common.Event;
using CloudSharp.Core.Messaging;
using CloudSharp.Infrastructure.Messaging.RedisStreams;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Entities;

namespace CloudSharp.Infrastructure.Persistence.Transactions;

/// <summary>DbContext와 수명이 같고 시도마다 새 수집 목록을 사용한다.</summary>
internal sealed class DomainEventCollector : IEventCollector
{
    private sealed record CaptureEntry(IDomainEvent Event, AggregateRoot? Owner, OutboxReferences? References);
    private readonly List<CaptureEntry> _entries = [];
    private readonly Dictionary<Guid, IDomainEvent> _byId = [];
    private int _saved;
    private bool _failed;
    internal bool InAttempt { get; private set; }

    public Guid? ManualTransaction { get; set; }

    public void BeginAttempt()
    {
        // 실행 전에 저장소가 등록한 EF 변경도 첫 시도에 포함한다.
        if (InAttempt || _saved != 0 || _failed)
            throw new InvalidOperationException("An event collection is already active.");
        InAttempt = true;
    }

    public void Capture(AggregateRoot owner, long? assignedId = null)
    {
        var events = owner.DomainEvents;
        if (events.Count == 0) return;
        var references = OutboxReferences.From(owner);
        if (references is not null && assignedId.HasValue)
            references = references with { AggregateId = assignedId.Value };
        foreach (var source in events)
            Track(new(source, owner, references));
    }

    public void Add(IDomainEvent domainEvent)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);
        if (!InAttempt) throw new InvalidOperationException("Redelivery requires a transaction.");
        Track(new(domainEvent, null, null));
    }

    private void Track(CaptureEntry entry)
    {
        if (_byId.TryAdd(entry.Event.EventId, entry.Event))
        {
            _entries.Add(entry);
        }
        else if (!_byId[entry.Event.EventId].Equals(entry.Event))
            throw new InvalidOperationException("A different event already uses this EventId.");
    }

    public async Task<int> StageAsync(AppDbContext db, CancellationToken ct)
    {
        if (_failed) throw new InvalidOperationException("A failed save must be rolled back.");
        var count = _entries.Count;
        if (count == _saved) return count;

        var activity = Activity.Current;
        var correlationId = activity?.GetTagItem("cloudsharp.correlation_id") as string ?? activity?.TraceId.ToString();
        for (var i = _saved; i < count; i++)
        {
            var entry = _entries[i];
            var source = entry.References is null ? entry.Event : await entry.References.ResolveAsync(db, entry.Event, ct);
            if (EventCatalog.Map(source, correlationId) is not { } scheduled) continue;

            var message = scheduled.Message;
            db.OutboxEvents.Add(new OutboxEventEntity
            {
                EventId = message.EventId,
                EventType = message.EventType,
                EventVersion = message.EventVersion,
                AggregateType = message.AggregateType,
                AggregatePublicId = message.AggregatePublicId,
                AggregateId = entry.References is { AggregateId: > 0 } keys ? keys.AggregateId : null,
                SpaceId = entry.References is { SpaceId: > 0 } space ? space.SpaceId : null,
                HeadersJson = JsonSerializer.Serialize(message.Headers, EventStreamCodec.Options),
                PayloadJson = JsonSerializer.Serialize(message.Payload, EventStreamCodec.Options),
                Status = OutboxStatus.Pending,
                AvailableAt = scheduled.AvailableAt,
                OccurredAt = message.OccurredAt,
                CreatedAt = DateTimeOffset.UtcNow,
            });
        }
        return count;
    }

    public void Saved(int count) => _saved = count;

    public void SaveFailed() => _failed = true;

    public void EnsureCanCommit()
    {
        if (_failed || _saved != _entries.Count)
            throw new InvalidOperationException("All captured events must be saved before commit.");
    }

    public void Committed()
    {
        foreach (var group in _entries.Take(_saved).Where(e => e.Owner is not null).GroupBy(e => e.Owner!))
            group.Key.RemoveDomainEvents(group.Select(e => e.Event));
        Reset();
    }

    public void Reset()
    {
        _byId.Clear();
        _entries.Clear();
        _saved = 0;
        _failed = false;
        InAttempt = false;
        ManualTransaction = null;
    }
}
