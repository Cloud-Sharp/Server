using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence.Workers;
using CloudSharp.Core.UseCases.Workers;
using FluentResults;

namespace CloudSharp.Core.Tests.UseCases.Workers;

internal sealed class RecordingDeliveries : IJobDeliveryStatusReader, IJobDeliveryAlerts
{
    public JobDeliveryGuard Guard => new(this, this, TimeSpan.FromMinutes(1));
    public List<(string Type, Guid Id)> Reads { get; } = [];
    public List<(Guid EventId, string Group, TimeSpan Age)> Alerts { get; } = [];
    public Func<string, Guid, JobDeliverySnapshot?> Snapshot { get; set; } = (_, _) => null;
    public IError? Error { get; set; }

    public Task<Result<JobDeliverySnapshot?>> ReadLatestAsync(
        string eventType, Guid aggregatePublicId, CancellationToken cancellationToken = default)
    {
        Reads.Add((eventType, aggregatePublicId));
        return Task.FromResult(Error is null ? Result.Ok(Snapshot(eventType, aggregatePublicId))
            : Result.Fail<JobDeliverySnapshot?>(Error));
    }

    public void Suspected(Guid eventId, string consumerGroup, TimeSpan elapsed) =>
        Alerts.Add((eventId, consumerGroup, elapsed));
}
