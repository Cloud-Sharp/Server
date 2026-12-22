using CloudSharp.Core.Abstractions.Messaging;

namespace CloudSharp.Api.Workers;

internal sealed class ConsumerGroupWorker(
    IConsumerGroupRunner runner, ILogger<ConsumerGroupWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var delay = 250;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var count = await runner.ConsumeAsync(stoppingToken);
                delay = 250;
                if (count == 0) await Task.Delay(delay, stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError("Worker group {ConsumerGroup} interrupted ({ErrorType})",
                    runner.ConsumerGroup, ex.GetType().Name);
                await Task.Delay(delay + Random.Shared.Next(delay / 4), stoppingToken);
                delay = Math.Min(delay * 2, 30_000);
            }
        }
    }
}
