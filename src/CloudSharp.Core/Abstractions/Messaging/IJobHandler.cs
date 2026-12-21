using CloudSharp.Core.Messaging;
using FluentResults;

namespace CloudSharp.Core.Abstractions.Messaging;

public enum JobMode { Transactional, Leased }

public sealed record JobContext(
    Guid JobId, int Attempt, string ConsumerGroup, string ConsumerName, Guid SourceEventId)
{
    public string LeaseOwner => FormattableString.Invariant($"{JobId:N}:{Attempt}");
}

public enum JobNoticeLevel { Information, Warning, Error }

public sealed record JobNotice(JobNoticeLevel Level, string Code, string? Cause = null);

public abstract record JobOutcome
{
    public sealed record Succeeded(string? ResultJson = null, JobNotice? Notice = null) : JobOutcome;
    public sealed record Failed(string ErrorCode) : JobOutcome;
    public sealed record Deferred : JobOutcome;
}

public interface IJobHandler
{
    string ConsumerGroup { get; }
    string EventType { get; }
    IReadOnlySet<int> SupportedVersions { get; }
    JobMode Mode { get; }
    int ContractVersion { get; }

    Task<Result<JobOutcome>> HandleAsync(
        JobContext context, StreamEvent message, CancellationToken cancellationToken = default);
}
