using System.Collections.Frozen;
using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Messaging;
using FluentResults;

namespace CloudSharp.Core.Workers.Handlers;

/// <summary>v1 이벤트 한 종류를 점유 후 실행하는 업무 처리기의 공통 선언이다. 업무 트랜잭션은 호출하는 유즈케이스가 연다.</summary>
public abstract class LeasedJobHandler(string consumerGroup, string eventType) : IJobHandler
{
    private static readonly FrozenSet<int> Versions = new[] { 1 }.ToFrozenSet();

    public string ConsumerGroup => consumerGroup;
    public string EventType => eventType;
    public IReadOnlySet<int> SupportedVersions => Versions;
    public JobMode Mode => JobMode.Leased;
    public int ContractVersion => 1;

    public abstract Task<Result<JobOutcome>> HandleAsync(
        JobContext context, StreamEvent message, CancellationToken cancellationToken = default);
}
