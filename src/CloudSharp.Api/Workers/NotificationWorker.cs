using CloudSharp.Core.Abstractions.Messaging;

namespace CloudSharp.Api.Workers;

internal sealed class NotificationWorker(
    INotificationConsumer consumer, ILogger<NotificationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var delay = 250;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var count = await consumer.ConsumeAsync(stoppingToken);
                delay = 250;
                if (count == 0)
                {
                    await Task.Delay(delay, stoppingToken);
                }
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                // 확인하지 못한 메시지는 pending으로 남겨 다음 인계 때 이력부터 확인한다.
                logger.LogError("Notification delivery interrupted ({ErrorType})", ex.GetType().Name);
                await Task.Delay(delay + Random.Shared.Next(delay / 4), stoppingToken);
                delay = Math.Min(delay * 2, 30_000);
            }
        }
    }
}
