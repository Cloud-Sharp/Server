using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using FluentResults;

namespace CloudSharp.Core.Domain.Workers;

/// <summary>
/// 한 이벤트에 대한 한 그룹의 실행 이력. 점유 전이는 관찰한 시각으로 검사하며
/// 저장 시에도 DB 시각과 원래 회차를 조건으로 갱신해야 한다.
/// </summary>
public sealed class WorkerJobExecution
{
    private static readonly JobDeliveryValidator DeliveryValidator = new();

    public long Id { get; private init; }
    public Guid JobId { get; private init; }
    public JobDelivery Delivery { get; private set; }
    public JobExecutionKey Key => Delivery.Key;
    public JobExecutionStatus Status { get; private set; }
    public int Attempt { get; private set; }
    public DateTimeOffset StartedAt { get; private init; }
    public DateTimeOffset HeartbeatAt { get; private set; }
    public DateTimeOffset? LeaseExpiresAt { get; private set; }
    public JobLease? Lease => LeaseExpiresAt is { } expiry ? new JobLease(JobId, Attempt, expiry - HeartbeatAt) : null;
    public DateTimeOffset? CompletedAt { get; private set; }
    public string? ResultJson { get; private set; }
    public Guid? FailureId { get; private set; }
    public string? LastErrorCode { get; private set; }
    public string? DlqMessageId { get; private set; }

    private WorkerJobExecution() { }

    /// <summary>장기 작업의 첫 점유. 재전달은 기존 이력에서 TakeOver를 사용한다.</summary>
    public static Result<WorkerJobExecution> Create(JobDelivery delivery, DateTimeOffset now, TimeSpan leaseDuration)
    {
        if (!CanSetLease(now, leaseDuration))
        {
            return Result.Fail<WorkerJobExecution>(Invalid("A lease requires a UTC start and a positive duration."));
        }

        var validation = DeliveryValidator.Validate(delivery);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<WorkerJobExecution>();
        }

        return Result.Ok(new WorkerJobExecution
        {
            JobId = Guid.CreateVersion7(now),
            Delivery = delivery,
            Status = JobExecutionStatus.Processing,
            Attempt = 1,
            StartedAt = now,
            HeartbeatAt = now,
            LeaseExpiresAt = now + leaseDuration,
        });
    }

    /// <summary>단일 트랜잭션 업무는 점유 행 없이 성공 또는 실패 이력을 직접 등록한다.</summary>
    public static Result<WorkerJobExecution> RecordTransactional(
        JobDelivery delivery, Guid jobId, DateTimeOffset startedAt, DateTimeOffset completedAt,
        string? resultJson = null, string? errorCode = null)
    {
        var validation = DeliveryValidator.Validate(delivery);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<WorkerJobExecution>();
        }

        if (!JobValidation.IsPublicId(jobId) || !JobValidation.IsTime(startedAt)
            || !JobValidation.IsTime(completedAt) || completedAt < startedAt
            || (errorCode is null ? !JobValidation.IsResultSummary(resultJson)
                : resultJson is not null || !JobValidation.IsFailureCode(errorCode)))
        {
            return Result.Fail<WorkerJobExecution>(Invalid("Invalid transactional job outcome."));
        }

        var execution = new WorkerJobExecution
        {
            Delivery = delivery,
            JobId = jobId,
            Attempt = 1,
            StartedAt = startedAt,
            HeartbeatAt = startedAt,
        };
        execution.Finish(completedAt, resultJson, errorCode);
        return Result.Ok(execution);
    }

    /// <summary>저장한 ID와 시각을 그대로 복원한다. 잘못된 행을 신규 작업으로 취급하지 않는다.</summary>
    public static WorkerJobExecution Reconstitute(
        long id, Guid jobId, JobDelivery delivery, JobExecutionStatus status, int attempt,
        DateTimeOffset startedAt, DateTimeOffset heartbeatAt, DateTimeOffset? leaseExpiresAt,
        DateTimeOffset? completedAt, string? resultJson, Guid? failureId, string? lastErrorCode,
        string? dlqMessageId)
    {
        if (id < 0 || !JobValidation.IsPublicId(jobId) || !DeliveryValidator.Validate(delivery).IsValid
            || attempt < 1 || !JobValidation.IsTime(startedAt) || !JobValidation.IsTime(heartbeatAt)
            || heartbeatAt < startedAt || completedAt is { } end && (!JobValidation.IsTime(end) || end < heartbeatAt))
        {
            throw new ArgumentException("Invalid job identity, attempt or timestamps.");
        }

        var validState = status switch
        {
            JobExecutionStatus.Processing => completedAt is null && leaseExpiresAt is { } expiry
                && JobValidation.IsTime(expiry) && expiry > heartbeatAt
                && resultJson is null && failureId is null && lastErrorCode is null && dlqMessageId is null,
            JobExecutionStatus.Succeeded => completedAt.HasValue && leaseExpiresAt is null
                && failureId is null && lastErrorCode is null && dlqMessageId is null
                && JobValidation.IsResultSummary(resultJson),
            JobExecutionStatus.Failed or JobExecutionStatus.Dead => completedAt.HasValue && leaseExpiresAt is null
                && failureId is { } failure && JobValidation.IsPublicId(failure)
                && resultJson is null && JobValidation.IsFailureCode(lastErrorCode)
                && (status == JobExecutionStatus.Failed ? dlqMessageId is null : JobValidation.IsReference(dlqMessageId)),
            _ => false,
        };
        if (!validState)
        {
            throw new ArgumentException("Invalid persisted job execution state.", nameof(status));
        }

        return new WorkerJobExecution
        {
            Id = id,
            JobId = jobId,
            Delivery = delivery,
            Status = status,
            Attempt = attempt,
            StartedAt = startedAt,
            HeartbeatAt = heartbeatAt,
            LeaseExpiresAt = leaseExpiresAt,
            CompletedAt = completedAt,
            ResultJson = resultJson,
            FailureId = failureId,
            LastErrorCode = lastErrorCode,
            DlqMessageId = dlqMessageId,
        };
    }

    public Result TakeOver(string consumerName, string sourceMessageId, DateTimeOffset now, TimeSpan leaseDuration)
    {
        if (Status != JobExecutionStatus.Processing || Attempt == int.MaxValue || !CanSetLease(now, leaseDuration)
            || !JobValidation.IsReference(consumerName) || !JobValidation.IsReference(sourceMessageId))
        {
            return Result.Fail(Invalid("Invalid job takeover."));
        }

        if (LeaseExpiresAt > now)
        {
            return Result.Fail(new JobError(ErrorCodes.Job.Duplicate, "The job still has an active lease."));
        }

        Delivery = Delivery with { ConsumerName = consumerName, SourceMessageId = sourceMessageId };
        Attempt++;
        HeartbeatAt = now;
        LeaseExpiresAt = now + leaseDuration;
        return Result.Ok();
    }

    public Result Renew(JobLease lease, DateTimeOffset now)
    {
        if (!HoldsLease(lease, now))
        {
            return Result.Fail(LeaseLost());
        }

        if (!CanSetLease(now, lease.Duration))
        {
            return Result.Fail(Invalid("Invalid job lease renewal."));
        }

        HeartbeatAt = now;
        LeaseExpiresAt = now + lease.Duration;
        return Result.Ok();
    }

    public Result Succeed(JobLease lease, DateTimeOffset now, string? resultJson = null)
    {
        if (!HoldsLease(lease, now))
        {
            return Result.Fail(LeaseLost());
        }

        if (!JobValidation.IsResultSummary(resultJson))
        {
            return Result.Fail(Invalid("Job result summaries must be JSON objects."));
        }

        Finish(now, resultJson, null);
        return Result.Ok();
    }

    public Result Fail(JobLease lease, DateTimeOffset now, string errorCode)
    {
        if (!HoldsLease(lease, now))
        {
            return Result.Fail(LeaseLost());
        }

        if (!JobValidation.IsFailureCode(errorCode))
        {
            return Result.Fail(Invalid("A confirmed job failure requires an error code."));
        }

        Finish(now, null, errorCode);
        return Result.Ok();
    }

    /// <summary>동일 실패를 다시 확인해도 최초로 기록한 DLQ 메시지 ID를 유지한다.</summary>
    public Result ConfirmDead(Guid jobId, int attempt, Guid failureId, string dlqMessageId)
    {
        if (JobId != jobId || Attempt != attempt || FailureId != failureId
            || Status is not (JobExecutionStatus.Failed or JobExecutionStatus.Dead)
            || !JobValidation.IsReference(dlqMessageId))
        {
            return Result.Fail(Invalid("The DLQ receipt does not match the recorded failure."));
        }

        if (Status == JobExecutionStatus.Failed)
        {
            DlqMessageId = dlqMessageId;
            Status = JobExecutionStatus.Dead;
        }
        return Result.Ok();
    }

    private void Finish(DateTimeOffset now, string? resultJson, string? errorCode)
    {
        Status = errorCode is null ? JobExecutionStatus.Succeeded : JobExecutionStatus.Failed;
        CompletedAt = now;
        LeaseExpiresAt = null;
        FailureId = errorCode is null ? null : Guid.CreateVersion7(now);
        LastErrorCode = errorCode;
        ResultJson = resultJson;
    }

    private bool HoldsLease(JobLease lease, DateTimeOffset now) =>
        Status == JobExecutionStatus.Processing && Lease == lease
        && JobValidation.IsTime(now) && now >= HeartbeatAt && now < LeaseExpiresAt;

    private static bool CanSetLease(DateTimeOffset now, TimeSpan duration) =>
        JobValidation.IsTime(now) && JobValidation.IsDuration(duration) && duration <= DateTimeOffset.MaxValue - now;

    private static JobError Invalid(string message) => new(ErrorCodes.Job.ProcessingFailed, message);

    private static JobError LeaseLost() => new(ErrorCodes.Job.LeaseLost, "The job lease is no longer current.");
}
