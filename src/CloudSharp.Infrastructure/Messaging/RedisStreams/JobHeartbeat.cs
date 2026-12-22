using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Domain.Workers;
using CloudSharp.Core.UseCases;
using CloudSharp.Core.UseCases.Workers;
using CloudSharp.Core.UseCases.Workers.Dtos;
using CloudSharp.Core.UseCases.Workers.LeaseRenewals;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace CloudSharp.Infrastructure.Messaging.RedisStreams;

internal sealed class JobHeartbeat(
    WorkerJobSettings settings, IServiceScopeFactory scopes, ILogger<JobHeartbeat> logger) : IJobHeartbeat
{
    public Task<IJobHeartbeatRun> StartAsync(
        JobLease lease, JobDelivery delivery, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var interval = settings.Groups[delivery.Key.ConsumerGroup].HeartbeatInterval;
        return Task.FromResult<IJobHeartbeatRun>(new Run(this, interval, lease, delivery, cancellationToken));
    }

    private async Task<JobHeartbeatOutcome?> RenewAsync(JobLease lease, JobDelivery delivery, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var renew = scope.ServiceProvider.GetRequiredService<IUseCase<RenewJobLeaseCommand, RenewJobLeaseResultDto>>();
        var result = await renew.ExecuteAsync(new(lease), ct);
        if (result.IsFailed) return JobHeartbeatOutcome.RenewalFailed;
        if (result.Value != RenewJobLeaseResultDto.Renewed) return JobHeartbeatOutcome.LeaseLost;

        // WK-03 커밋 후에만 PEL 유휴 시간을 초기화한다. JUSTID는 전달 횟수를 올리지 않는다.
        var db = scope.ServiceProvider.GetRequiredService<IConnectionMultiplexer>().GetDatabase();
        var ids = await db.StreamClaimIdsOnlyAsync(EventStreamCodec.Stream, delivery.Key.ConsumerGroup,
            delivery.ConsumerName, 0, [delivery.SourceMessageId]).WaitAsync(ct);
        return ids.Length == 1 ? null : JobHeartbeatOutcome.RenewalFailed;
    }

    private sealed class Run : IJobHeartbeatRun
    {
        private readonly PeriodicTimer _timer;
        private readonly CancellationTokenSource _handler;
        private readonly Task<JobHeartbeatOutcome> _loop;

        public CancellationToken CancellationToken => _handler.Token;

        public Run(JobHeartbeat owner, TimeSpan interval, JobLease lease, JobDelivery delivery, CancellationToken ct)
        {
            _timer = new PeriodicTimer(interval);
            _handler = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _loop = MonitorAsync(owner, lease, delivery, ct);
        }

        private async Task<JobHeartbeatOutcome> MonitorAsync(
            JobHeartbeat owner, JobLease lease, JobDelivery delivery, CancellationToken ct)
        {
            try
            {
                while (await _timer.WaitForNextTickAsync(ct))
                {
                    if (await owner.RenewAsync(lease, delivery, ct) is { } stopped)
                    {
                        await _handler.CancelAsync();
                        return stopped;
                    }
                }
                return JobHeartbeatOutcome.Stopped;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return JobHeartbeatOutcome.Stopped;
            }
            catch (Exception error)
            {
                owner.LogFailure(lease, error);
                await _handler.CancelAsync();
                return JobHeartbeatOutcome.RenewalFailed;
            }
        }

        public async Task<JobHeartbeatOutcome> StopAsync()
        {
            // 진행 중인 갱신은 취소하지 않고 완료 결과를 확인한 뒤 WK-01이 확정한다.
            _timer.Dispose();
            try { return await _loop; }
            finally { _handler.Dispose(); }
        }
    }

    private void LogFailure(JobLease lease, Exception error) =>
        logger.LogError("Heartbeat failed for {JobId}/{Attempt} ({ErrorType})",
            lease.JobId, lease.Attempt, error.GetType().Name);
}
