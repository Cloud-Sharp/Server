using CloudSharp.Core.Abstractions.Persistence.Workers;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Workers;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Entities;
using CloudSharp.Infrastructure.Persistence.Transactions;
using Dapper;
using FluentResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Workers;

/// <summary>PostgreSQL 실행 이력 조회·등록과 원자적 점유·완료·격리 변경을 제공한다.</summary>
internal sealed class JobExecutionRepository(
    AppDbContext dbContext,
    DapperDbSession session) : IJobExecutionRepository
{
    private const string Projection = """
        execution.id AS Id, execution.job_id AS JobId, execution.source_event_id AS SourceEventId,
        execution.consumer_group AS ConsumerGroup, execution.source_stream_id AS SourceStreamId,
        execution.job_type AS JobType, execution.job_version AS JobVersion,
        execution.status::text AS Status, execution.consumer_name AS ConsumerName,
        execution.attempt AS Attempt, execution.failure_id AS FailureId,
        execution.dlq_message_id AS DlqMessageId, execution.result_json::text AS ResultJson,
        execution.last_error_code AS LastErrorCode, execution.started_at AS StartedAt,
        execution.heartbeat_at AS HeartbeatAt, execution.lease_expires_at AS LeaseExpiresAt,
        execution.completed_at AS CompletedAt
        """;

    private const string ReadSql = $"""
        WITH db_clock AS MATERIALIZED (
            SELECT clock_timestamp() AS ObservedAt
        )
        SELECT {Projection}, clock.ObservedAt AS ObservedAt
        FROM db_clock AS clock
        LEFT JOIN worker_job_executions AS execution
          ON execution.source_event_id = @SourceEventId
         AND execution.consumer_group = @ConsumerGroup
        """;

    private const string LockSql = """
        SELECT pg_advisory_xact_lock(hashtextextended(@LockKey, 0))
        """;

    private const string StartSql = $"""
        WITH db_clock AS MATERIALIZED (
            SELECT clock_timestamp() AS ObservedAt
        )
        INSERT INTO worker_job_executions AS execution
            (job_id, source_event_id, consumer_group, source_stream_id, job_type, job_version,
             status, consumer_name, attempt, failure_id, dlq_message_id, result_json, last_error_code,
             started_at, heartbeat_at, lease_expires_at, completed_at)
        SELECT @JobId, @SourceEventId, @ConsumerGroup, @SourceStreamId, @JobType, @JobVersion,
               'PROCESSING'::worker_execution_status_t, @ConsumerName, 1,
               NULL, NULL, NULL, NULL,
               clock.ObservedAt, clock.ObservedAt, clock.ObservedAt + @Duration, NULL
        FROM db_clock AS clock
        ON CONFLICT (source_event_id, consumer_group) DO NOTHING
        RETURNING {Projection}
        """;

    private const string TakeOverSql = $"""
        WITH db_clock AS MATERIALIZED (
            SELECT clock_timestamp() AS ObservedAt
        )
        UPDATE worker_job_executions AS execution
           SET attempt = execution.attempt + 1,
               consumer_name = @ConsumerName,
               source_stream_id = @SourceStreamId,
               heartbeat_at = clock.ObservedAt,
               lease_expires_at = clock.ObservedAt + @Duration
          FROM db_clock AS clock
         WHERE execution.job_id = @JobId
           AND execution.source_event_id = @SourceEventId
           AND execution.consumer_group = @ConsumerGroup
           AND execution.attempt = @ExpectedAttempt
           AND execution.lease_expires_at = @ExpectedLeaseExpiresAt
           AND execution.status = 'PROCESSING'::worker_execution_status_t
           AND execution.lease_expires_at <= clock.ObservedAt
        RETURNING {Projection}
        """;

    private const string RenewSql = """
        WITH db_clock AS MATERIALIZED (
            SELECT clock_timestamp() AS ObservedAt
        )
        UPDATE worker_job_executions AS execution
           SET heartbeat_at = clock.ObservedAt,
               lease_expires_at = clock.ObservedAt + @Duration
          FROM db_clock AS clock
         WHERE execution.job_id = @JobId
           AND execution.attempt = @Attempt
           AND execution.status = 'PROCESSING'::worker_execution_status_t
           AND execution.lease_expires_at > clock.ObservedAt
        """;

    private const string SucceedSql = $"""
        WITH db_clock AS MATERIALIZED (
            SELECT clock_timestamp() AS ObservedAt
        )
        UPDATE worker_job_executions AS execution
           SET status = 'SUCCEEDED'::worker_execution_status_t,
               result_json = @ResultJson::jsonb,
               completed_at = clock.ObservedAt,
               lease_expires_at = NULL
          FROM db_clock AS clock
         WHERE execution.job_id = @JobId
           AND execution.attempt = @Attempt
           AND execution.status = 'PROCESSING'::worker_execution_status_t
           AND execution.lease_expires_at > clock.ObservedAt
        RETURNING {Projection}
        """;

    private const string FailSql = $"""
        WITH db_clock AS MATERIALIZED (
            SELECT clock_timestamp() AS ObservedAt
        )
        UPDATE worker_job_executions AS execution
           SET status = 'FAILED'::worker_execution_status_t,
               result_json = NULL,
               failure_id = @FailureId,
               last_error_code = @ErrorCode,
               completed_at = clock.ObservedAt,
               lease_expires_at = NULL
          FROM db_clock AS clock
         WHERE execution.job_id = @JobId
           AND execution.attempt = @Attempt
           AND execution.status = 'PROCESSING'::worker_execution_status_t
           AND execution.lease_expires_at > clock.ObservedAt
        RETURNING {Projection}
        """;

    private const string ConfirmDeadSql = """
        UPDATE worker_job_executions
           SET status = 'DEAD'::worker_execution_status_t,
               dlq_message_id = @DlqMessageId
         WHERE job_id = @JobId
           AND attempt = @Attempt
           AND failure_id = @FailureId
           AND status = 'FAILED'::worker_execution_status_t
        """;

    public Task<Result<JobExecutionRead>> ReadAsync(
        JobExecutionKey key, CancellationToken cancellationToken = default) =>
        dbContext.ExecuteReadAsync(
            (context, ct) => ReadCoreAsync(context, key, ct),
            cancellationToken);

    public Task<Result<JobExecutionRead>> LockAndReadAsync(
        JobExecutionKey key, CancellationToken cancellationToken = default)
    {
        dbContext.RequireTransaction(cancellationToken);
        return dbContext.ExecuteReadAsync(
            async (context, ct) =>
            {
                var lockKey = $"{key.ConsumerGroup}/{key.SourceEventId:N}";
                var lockCommand = session.CreateCommand(
                    LockSql, new { LockKey = lockKey }, cancellationToken: ct);
                await context.Database.GetDbConnection().ExecuteAsync(lockCommand);
                return await ReadCoreAsync(context, key, ct);
            },
            cancellationToken);
    }

    public Task<Result> StageOutcomeAsync(
        WorkerJobExecution execution, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(execution);
        dbContext.RequireTransaction(cancellationToken);
        if (execution.Status is not (JobExecutionStatus.Succeeded or JobExecutionStatus.Failed)
            || execution.Attempt != 1 || execution.Id != 0)
        {
            throw new ArgumentException("Expected a new first-attempt transactional outcome.", nameof(execution));
        }

        dbContext.WorkerJobExecutions.Add(WorkerJobExecutionEntity.FromDomain(execution));
        return Task.FromResult(Result.Ok());
    }

    public Task<Result<WorkerJobExecution?>> TryAcquireAsync(
        JobClaim claim, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(claim);
        dbContext.RequireTransaction(cancellationToken);
        return claim switch
        {
            JobClaim.Start start => StartAsync(start, cancellationToken),
            JobClaim.TakeOver takeOver => TakeOverAsync(takeOver, cancellationToken),
            _ => throw new ArgumentOutOfRangeException(nameof(claim), claim, "Unknown job claim type."),
        };
    }

    public Task<Result<bool>> TryRenewAsync(
        JobLease lease, CancellationToken cancellationToken = default)
    {
        dbContext.RequireTransaction(cancellationToken);
        RequireMicrosecondDuration(lease.Duration);
        return ExecuteWriteAsync(async () =>
        {
            var command = session.CreateCommand(RenewSql, new
            {
                lease.JobId,
                lease.Attempt,
                lease.Duration,
            }, cancellationToken: cancellationToken);
            return await session.Connection.ExecuteAsync(command) == 1;
        });
    }

    public Task<Result<WorkerJobExecution?>> TryFinishAsync(
        JobCompletion completion, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(completion);
        dbContext.RequireTransaction(cancellationToken);
        return completion switch
        {
            JobCompletion.Succeeded succeeded => QueryExecutionAsync(
                SucceedSql,
                new { succeeded.Lease.JobId, succeeded.Lease.Attempt, succeeded.ResultJson },
                cancellationToken),
            JobCompletion.Failed failed => QueryExecutionAsync(
                FailSql,
                new
                {
                    failed.Lease.JobId,
                    failed.Lease.Attempt,
                    failed.FailureId,
                    failed.ErrorCode,
                },
                cancellationToken),
            _ => throw new ArgumentOutOfRangeException(nameof(completion), completion, "Unknown job completion type."),
        };
    }

    public Task<Result<bool>> TryConfirmDeadAsync(
        JobDeadConfirmation confirmation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(confirmation);
        dbContext.RequireTransaction(cancellationToken);
        return ExecuteWriteAsync(async () =>
        {
            var command = session.CreateCommand(ConfirmDeadSql, new
            {
                confirmation.JobId,
                confirmation.Attempt,
                confirmation.FailureId,
                confirmation.DlqMessageId,
            }, cancellationToken: cancellationToken);
            return await session.Connection.ExecuteAsync(command) == 1;
        });
    }

    private static async Task<JobExecutionRead> ReadCoreAsync(
        AppDbContext context, JobExecutionKey key, CancellationToken cancellationToken)
    {
        var command = new CommandDefinition(
            ReadSql,
            new { key.SourceEventId, key.ConsumerGroup },
            context.Database.CurrentTransaction?.GetDbTransaction(),
            cancellationToken: cancellationToken);
        var row = await context.Database.GetDbConnection().QuerySingleAsync<ExecutionRow>(command);
        return new JobExecutionRead(row.Id is null ? null : row.ToDomain(), row.ObservedAt);
    }

    private Task<Result<WorkerJobExecution?>> StartAsync(
        JobClaim.Start claim, CancellationToken cancellationToken)
    {
        RequireMicrosecondDuration(claim.Duration);
        var delivery = claim.Delivery;
        return QueryExecutionAsync(StartSql, new
        {
            claim.JobId,
            delivery.Key.SourceEventId,
            delivery.Key.ConsumerGroup,
            SourceStreamId = delivery.SourceMessageId,
            delivery.JobType,
            delivery.JobVersion,
            delivery.ConsumerName,
            claim.Duration,
        }, cancellationToken);
    }

    private Task<Result<WorkerJobExecution?>> TakeOverAsync(
        JobClaim.TakeOver claim, CancellationToken cancellationToken)
    {
        RequireMicrosecondDuration(claim.Duration);
        var delivery = claim.Delivery;
        return QueryExecutionAsync(TakeOverSql, new
        {
            claim.JobId,
            delivery.Key.SourceEventId,
            delivery.Key.ConsumerGroup,
            SourceStreamId = delivery.SourceMessageId,
            delivery.ConsumerName,
            claim.ExpectedAttempt,
            claim.ExpectedLeaseExpiresAt,
            claim.Duration,
        }, cancellationToken);
    }

    private Task<Result<WorkerJobExecution?>> QueryExecutionAsync(
        string sql, object parameters, CancellationToken cancellationToken) =>
        ExecuteWriteAsync<WorkerJobExecution?>(async () =>
        {
            var command = session.CreateCommand(sql, parameters, cancellationToken: cancellationToken);
            var row = await session.Connection.QuerySingleOrDefaultAsync<ExecutionRow>(command);
            return row?.ToDomain();
        });

    private static async Task<Result<T>> ExecuteWriteAsync<T>(Func<Task<T>> write)
    {
        try
        {
            return Result.Ok(await write());
        }
        catch (Exception exception) when (PostgresAvailabilityErrors.IsDependencyUnavailable(exception))
        {
            return Result.Fail<T>(CommonError.DependencyUnavailable());
        }
    }

    private static void RequireMicrosecondDuration(TimeSpan duration)
    {
        if (duration.Ticks % TimeSpan.TicksPerMicrosecond != 0)
        {
            throw new ArgumentException("Lease durations must use whole microseconds.", nameof(duration));
        }
    }

    private sealed class ExecutionRow
    {
        public long? Id { get; set; }
        public Guid JobId { get; set; }
        public Guid SourceEventId { get; set; }
        public string ConsumerGroup { get; set; } = null!;
        public string SourceStreamId { get; set; } = null!;
        public string JobType { get; set; } = null!;
        public int JobVersion { get; set; }
        public string Status { get; set; } = null!;
        public string ConsumerName { get; set; } = null!;
        public int Attempt { get; set; }
        public Guid? FailureId { get; set; }
        public string? DlqMessageId { get; set; }
        public string? ResultJson { get; set; }
        public string? LastErrorCode { get; set; }
        public DateTimeOffset StartedAt { get; set; }
        public DateTimeOffset HeartbeatAt { get; set; }
        public DateTimeOffset? LeaseExpiresAt { get; set; }
        public DateTimeOffset? CompletedAt { get; set; }
        public DateTimeOffset ObservedAt { get; set; }

        public WorkerJobExecution ToDomain()
        {
            if (Id is not { } id)
            {
                throw new InvalidOperationException("A persisted job execution requires an id.");
            }

            var status = Status switch
            {
                "PROCESSING" => WorkerExecutionStatus.Processing,
                "SUCCEEDED" => WorkerExecutionStatus.Succeeded,
                "FAILED" => WorkerExecutionStatus.Failed,
                "DEAD" => WorkerExecutionStatus.Dead,
                _ => throw new InvalidOperationException($"Unknown worker execution status: {Status}."),
            };
            return new WorkerJobExecutionEntity
            {
                Id = id,
                JobId = JobId,
                SourceEventId = SourceEventId,
                ConsumerGroup = ConsumerGroup,
                SourceStreamId = SourceStreamId,
                JobType = JobType,
                JobVersion = JobVersion,
                Status = status,
                ConsumerName = ConsumerName,
                Attempt = Attempt,
                FailureId = FailureId,
                DlqMessageId = DlqMessageId,
                ResultJson = ResultJson,
                LastErrorCode = LastErrorCode,
                StartedAt = StartedAt,
                HeartbeatAt = HeartbeatAt,
                LeaseExpiresAt = LeaseExpiresAt,
                CompletedAt = CompletedAt,
            }.ToDomain();
        }
    }
}
