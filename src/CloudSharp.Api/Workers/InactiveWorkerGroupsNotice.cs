namespace CloudSharp.Api.Workers;

/// <summary>등록되지 않아 업무 그룹을 열지 못하게 한 포트 이름이다. 비어 있으면 모든 그룹이 열렸다.</summary>
internal sealed record InactiveWorkerGroups(IReadOnlyList<string> MissingPorts);

/// <summary>열지 않은 그룹이 있으면 시작할 때 한 번 알린다. 그동안 그 그룹의 이벤트는 Stream에 쌓인다.</summary>
internal sealed class InactiveWorkerGroupsNotice(
    InactiveWorkerGroups groups, ILogger<InactiveWorkerGroupsNotice> logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (groups.MissingPorts.Count > 0)
            logger.LogWarning("Some worker groups are not started because these ports are not registered: {MissingPorts}",
                groups.MissingPorts);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
