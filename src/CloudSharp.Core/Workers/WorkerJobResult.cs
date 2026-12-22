using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Domain.Workers;

namespace CloudSharp.Core.Workers;

public enum JobAckReason { OutOfScope, AlreadyCompleted, Succeeded }

public enum JobHoldReason
{
    Unidentifiable, Uncataloged, LeaseActive, LeaseLost, Contention, Deferred, DependencyUnavailable, Timeout, Stopping
}

public sealed record JobFailure(
    JobExecutionKey Key, Guid JobId, int Attempt, Guid FailureId,
    DateTimeOffset FailedAt, string ErrorCode, string SourceMessageId);

/// <summary>수신한 메시지 한 건에 대해 실행기가 수행할 다음 동작이다.</summary>
public abstract record WorkerJobResult
{
    public sealed record Ack(JobAckReason Reason, JobNotice? Notice = null) : WorkerJobResult;
    public sealed record Hold(JobHoldReason Reason) : WorkerJobResult;
    public sealed record WriteDeadLetter(JobFailure Failure) : WorkerJobResult;
}
