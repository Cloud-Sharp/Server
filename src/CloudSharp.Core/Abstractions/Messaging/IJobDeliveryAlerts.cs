namespace CloudSharp.Core.Abstractions.Messaging;

public interface IJobDeliveryAlerts
{
    void Suspected(Guid eventId, string consumerGroup, TimeSpan elapsed);
}
