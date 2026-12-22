using System.Diagnostics.Metrics;
using CloudSharp.Core.Abstractions.Messaging;
using Microsoft.Extensions.Logging;

namespace CloudSharp.Infrastructure.Messaging;

internal sealed class JobDeliveryAlerts(ILogger<JobDeliveryAlerts> logger) : IJobDeliveryAlerts
{
    private static readonly Meter Meter = new("CloudSharp.Workers.Recovery");
    private static readonly Histogram<double> Age = Meter.CreateHistogram<double>("worker.delivery.suspected.age", "s");
    private readonly AlertWindow _window = new();

    public void Suspected(Guid eventId, string consumerGroup, TimeSpan elapsed)
    {
        Age.Record(elapsed.TotalSeconds, new KeyValuePair<string, object?>("consumer_group", consumerGroup));
        if (_window.ShouldReport($"{consumerGroup}/{eventId:N}"))
            logger.LogError("Suspected delivery loss for {EventId} in {ConsumerGroup} after {ElapsedSeconds} seconds",
                eventId, consumerGroup, elapsed.TotalSeconds);
    }
}
