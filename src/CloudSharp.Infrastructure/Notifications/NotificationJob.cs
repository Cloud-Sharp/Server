using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.Messaging;
using CloudSharp.Core.UseCases.Notifications;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Entities;
using FluentResults;
using Microsoft.EntityFrameworkCore;

namespace CloudSharp.Infrastructure.Notifications;

internal sealed record NotificationDelivery(
    Guid EventId, string EventType, string StreamId, string Consumer, StreamEvent? Message);

/// <summary>
/// 알림은 짧은 DB 작업이다. 한 트랜잭션 안에서 점유, 알림과 실행 결과를 함께 확정한다.
/// 중단되면 잠금과 미완료 변경이 같이 풀린다. Redis 호출은 이 트랜잭션 밖에서만 한다.
/// </summary>
internal sealed class NotificationJob(
    AppDbContext db, ITransactionExecutor transactions, IUnitOfWork unit, INotificationStore inbox, IClock clock)
{
    public async Task<WorkerJobExecutionEntity> ExecuteAsync(NotificationDelivery delivery, CancellationToken ct)
    {
        var message = delivery.Message;
        if (message is null || !EventCatalog.IsValid(message, EventCatalog.Routes[delivery.EventType]))
        {
            return Require(await CommitAsync(delivery, "JOB_SCHEMA_UNSUPPORTED", ct));
        }

        try
        {
            var result = await CommitAsync(delivery, null, ct);
            if (result.IsSuccess || result.Errors.Any(e =>
                    e.Metadata.TryGetValue(CloudSharpError.ErrorCodeMetadataKey, out var code)
                    && code as string == ErrorCodes.Common.DependencyUnavailable))
            {
                return Require(result);
            }
        }
        catch (Exception e) when (e is not (OperationCanceledException or NotificationStorageUnavailableException
            or TimeoutException) && !PostgresAvailabilityErrors.IsDependencyUnavailable(e))
        {
            // 처리 실패로 롤백된 경우에만 아래 별도 트랜잭션에서 격리한다.
        }
        return Require(await CommitAsync(delivery, "JOB_PROCESSING_FAILED", ct));
    }

    private Task<Result<WorkerJobExecutionEntity>> CommitAsync(
        NotificationDelivery delivery, string? error, CancellationToken cancellationToken) =>
        transactions.ExecuteAsync<WorkerJobExecutionEntity>(async ct =>
        {
            // 메시지 ID가 다른 중복 발행도 동일한 키로 직렬화한다.
            var key = $"{Consumers.Notification}/{delivery.EventId:N}";
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);
            var existing = await db.WorkerJobExecutions.AsNoTracking().SingleOrDefaultAsync(j =>
                j.SourceEventId == delivery.EventId && j.ConsumerGroup == Consumers.Notification, ct);
            if (existing is not null)
            {
                return Result.Ok(existing);
            }

            var started = clock.UtcNow;
            if (error is null && NotificationProjection.Plan(delivery.Message!) is { } plan)
            {
                var added = await inbox.StageAsync(delivery.Message!, plan, started, ct);
                if (added.IsFailed)
                {
                    return Result.Fail<WorkerJobExecutionEntity>(added.Errors);
                }
            }

            var job = new WorkerJobExecutionEntity
            {
                JobId = Guid.CreateVersion7(started),
                SourceEventId = delivery.EventId,
                SourceStreamId = delivery.StreamId,
                ConsumerGroup = Consumers.Notification,
                ConsumerName = delivery.Consumer,
                JobType = delivery.EventType,
                JobVersion = 1,
                Attempt = 1,
                Status = error is null ? WorkerExecutionStatus.Succeeded : WorkerExecutionStatus.Failed,
                FailureId = error is null ? null : Guid.CreateVersion7(started),
                LastErrorCode = error,
                StartedAt = started,
                HeartbeatAt = started,
                CompletedAt = clock.UtcNow,
            };
            db.WorkerJobExecutions.Add(job);
            var saved = await unit.SaveChangesAsync(ct);
            return saved.IsFailed ? Result.Fail<WorkerJobExecutionEntity>(saved.Errors) : Result.Ok(job);
        }, cancellationToken: cancellationToken);

    public async Task ConfirmDeadAsync(WorkerJobExecutionEntity job, string dlqId, CancellationToken ct)
    {
        var changed = await db.WorkerJobExecutions.Where(j => j.JobId == job.JobId
                && j.Status == WorkerExecutionStatus.Failed && j.FailureId == job.FailureId && j.Attempt == job.Attempt)
            .ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, WorkerExecutionStatus.Dead)
                .SetProperty(j => j.DlqMessageId, dlqId), ct);
        if (changed != 1)
        {
            throw new InvalidOperationException("Execution changed while confirming the DLQ.");
        }
    }

    private static WorkerJobExecutionEntity Require(Result<WorkerJobExecutionEntity> result) =>
        result.IsSuccess ? result.Value : throw new NotificationStorageUnavailableException();
}

internal sealed class NotificationStorageUnavailableException : Exception;
