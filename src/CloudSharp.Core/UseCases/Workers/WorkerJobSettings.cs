using CloudSharp.Core.Abstractions.Messaging;

namespace CloudSharp.Core.UseCases.Workers;

public sealed record WorkerJobGroupSettings(JobMode Mode, TimeSpan LeaseDuration)
{
    public int Concurrency { get; init; } = 1;
    public TimeSpan HeartbeatInterval { get; init; }
    public TimeSpan ClaimIdle { get; init; }
    public TimeSpan ShutdownGrace { get; init; }
}

public sealed record WorkerJobSettings(IReadOnlyDictionary<string, WorkerJobGroupSettings> Groups);
