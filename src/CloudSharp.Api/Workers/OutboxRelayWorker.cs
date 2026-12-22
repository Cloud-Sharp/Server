using CloudSharp.Core.Abstractions.Messaging;

namespace CloudSharp.Api.Workers;

internal sealed class OutboxRelayWorker(
    IServiceScopeFactory scopes, ILogger<OutboxRelayWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var delay = 250;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var count = await PublishAsync(stoppingToken);
                delay = 250;
                if (count == 0) await Task.Delay(delay, stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError("Outbox relay interrupted ({ErrorType})", ex.GetType().Name);
                await Task.Delay(delay + Random.Shared.Next(delay / 4), stoppingToken);
                delay = Math.Min(delay * 2, 30_000);
            }
        }
    }

    private async Task<int> PublishAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IOutboxRelay>().PublishBatchAsync(ct);
    }
}
