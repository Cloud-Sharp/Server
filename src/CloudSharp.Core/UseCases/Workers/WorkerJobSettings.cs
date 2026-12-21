using CloudSharp.Core.Abstractions.Messaging;

namespace CloudSharp.Core.UseCases.Workers;

public sealed record WorkerJobGroupSettings(JobMode Mode, TimeSpan LeaseDuration);

public sealed record WorkerJobSettings(IReadOnlyDictionary<string, WorkerJobGroupSettings> Groups);
