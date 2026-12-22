using CloudSharp.Core.Domain.Workers;

namespace CloudSharp.Core.Abstractions.Messaging;

public enum JobHeartbeatOutcome
{
    Stopped = 1,
    LeaseLost,
    RenewalFailed,
}

/// <summary>점유 작업의 주기 갱신을 시작한다. 갱신은 업무와 다른 scope에서 실행한다.</summary>
public interface IJobHeartbeat
{
    Task<IJobHeartbeatRun> StartAsync(
        JobLease lease, JobDelivery delivery, CancellationToken cancellationToken = default);
}

/// <summary>실행 중인 점유 갱신. 토큰은 점유 상실과 호스트 종료 때 취소된다.</summary>
public interface IJobHeartbeatRun
{
    CancellationToken CancellationToken { get; }

    /// <summary>새 갱신을 중지하고 진행 중인 갱신이 끝날 때까지 기다린다.</summary>
    Task<JobHeartbeatOutcome> StopAsync();
}
