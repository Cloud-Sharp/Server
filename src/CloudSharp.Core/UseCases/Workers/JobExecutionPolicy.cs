using CloudSharp.Core.Domain.Workers;

namespace CloudSharp.Core.UseCases.Workers;

public enum JobExecutionDisposition
{
    Acquire,
    AlreadyCompleted,
    WriteDeadLetter,
    LeaseActive,
}

public static class JobExecutionPolicy
{
    public static JobExecutionDisposition Evaluate(WorkerJobExecution? history, DateTimeOffset observedAt) =>
        history?.Status switch
        {
            null => JobExecutionDisposition.Acquire,
            JobExecutionStatus.Succeeded or JobExecutionStatus.Dead => JobExecutionDisposition.AlreadyCompleted,
            JobExecutionStatus.Failed => JobExecutionDisposition.WriteDeadLetter,
            JobExecutionStatus.Processing when history.LeaseExpiresAt > observedAt => JobExecutionDisposition.LeaseActive,
            JobExecutionStatus.Processing => JobExecutionDisposition.Acquire,
            _ => throw new ArgumentOutOfRangeException(nameof(history)),
        };
}
