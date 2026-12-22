using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence.Workers;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.Domain.Workers;
using CloudSharp.Core.Messaging;
using FluentResults;

namespace CloudSharp.Core.Workers;

public sealed class WorkerJobPipeline : IWorkerJobPipeline
{
    private IJobExecutionRepository JobExecutions { get; }
    private ITransactionExecutor TransactionExecutor { get; }
    private IUnitOfWork UnitOfWork { get; }
    private IJobHandlerLookup Handlers { get; }
    private IJobHeartbeat Heartbeat { get; }
    private IClock Clock { get; }
    private WorkerJobSettings Settings { get; }

    public WorkerJobPipeline(
        IJobExecutionRepository jobExecutions,
        ITransactionExecutor transactionExecutor,
        IUnitOfWork unitOfWork,
        IJobHandlerLookup handlers,
        IJobHeartbeat heartbeat,
        IClock clock,
        WorkerJobSettings settings)
    {
        JobExecutions = jobExecutions;
        TransactionExecutor = transactionExecutor;
        UnitOfWork = unitOfWork;
        Handlers = handlers;
        Heartbeat = heartbeat;
        Clock = clock;
        Settings = settings;
    }

    public async Task<Result<WorkerJobResult>> ExecuteAsync(
        ReceivedJobMessage received, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(received);
        cancellationToken.ThrowIfCancellationRequested();

        var validation = new ReceivedJobMessageValidator().Validate(received);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<WorkerJobResult>();
        }

        var assignment = EventCatalog.AssignJob(received.EventId, received.EventType, received.Message);
        if (assignment.Kind == JobAssignmentKind.Unidentifiable)
        {
            return Result.Ok<WorkerJobResult>(
                new WorkerJobResult.Hold(JobHoldReason.Unidentifiable));
        }

        if (assignment.Kind == JobAssignmentKind.Uncataloged)
        {
            return Result.Ok<WorkerJobResult>(
                new WorkerJobResult.Hold(JobHoldReason.Uncataloged));
        }

        if (assignment.Kind == JobAssignmentKind.NoJob || assignment.ConsumerGroup != received.ConsumerGroup)
        {
            return Result.Ok<WorkerJobResult>(
                new WorkerJobResult.Ack(JobAckReason.OutOfScope));
        }

        if (!Settings.Groups.TryGetValue(received.ConsumerGroup, out var group))
        {
            return Result.Fail<WorkerJobResult>(CommonError.DependencyUnavailable());
        }

        return group.Mode == JobMode.Transactional
            ? await ExecuteTransactionalAsync(received, cancellationToken).ConfigureAwait(false)
            : await ExecuteLeasedAsync(received, group, assignment, cancellationToken).ConfigureAwait(false);
    }

    private async Task<Result<WorkerJobResult>> ExecuteLeasedAsync(
        ReceivedJobMessage received,
        WorkerJobGroupSettings group,
        JobAssignment assignment,
        CancellationToken cancellationToken)
    {
        var key = new JobExecutionKey(received.EventId!.Value, received.ConsumerGroup);
        var acquisition = await TransactionExecutor.ExecuteAsync<LeaseAcquisition>(async token =>
        {
            var read = await JobExecutions.ReadAsync(key, token).ConfigureAwait(false);
            if (read.IsFailed)
            {
                return Result.Fail<LeaseAcquisition>(read.Errors);
            }

            var history = read.Value.Execution;
            if (ExistingResult(history, read.Value.ObservedAt) is { } existing)
            {
                return Result.Ok(LeaseAcquisition.Completed(existing));
            }

            var handler = assignment.Kind == JobAssignmentKind.Quarantine
                ? null
                : Handlers.Find(received.ConsumerGroup, received.EventType!);
            var delivery = new JobDelivery(key, received.SourceMessageId, received.ConsumerName,
                received.EventType!, handler?.ContractVersion ?? 1);
            JobClaim claim = history is null
                ? new JobClaim.Start(delivery, Guid.CreateVersion7(read.Value.ObservedAt), group.LeaseDuration)
                : new JobClaim.TakeOver(delivery, history.JobId, history.Attempt,
                    history.LeaseExpiresAt!.Value, group.LeaseDuration);
            var acquired = await JobExecutions.TryAcquireAsync(claim, token).ConfigureAwait(false);
            if (acquired.IsFailed)
            {
                return Result.Fail<LeaseAcquisition>(acquired.Errors);
            }

            if (acquired.Value is not null)
            {
                return Result.Ok(LeaseAcquisition.Acquired(acquired.Value, handler));
            }

            var reread = await JobExecutions.ReadAsync(key, token).ConfigureAwait(false);
            if (reread.IsFailed)
            {
                return Result.Fail<LeaseAcquisition>(reread.Errors);
            }

            var result = ExistingResult(reread.Value.Execution, reread.Value.ObservedAt)
                ?? new WorkerJobResult.Hold(JobHoldReason.Contention);
            return Result.Ok(LeaseAcquisition.Completed(result));
        }, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (acquisition.IsFailed)
        {
            return Result.Fail<WorkerJobResult>(acquisition.Errors);
        }

        if (acquisition.Value.Result is { } completed)
        {
            return Result.Ok(completed);
        }

        var execution = acquisition.Value.Execution!;
        var handler = acquisition.Value.Handler;
        var contractError = assignment.Kind == JobAssignmentKind.Quarantine
            ? assignment.ErrorCode
            : JobFailurePolicy.CheckContract(handler, key.SourceEventId, received.EventType!, received.Message);
        if (contractError is not null)
        {
            return await FinalizeLeasedAsync(key, execution,
                new JobFailureClassification.Failed(contractError), cancellationToken).ConfigureAwait(false);
        }

        var lease = execution.Lease!.Value;
        var heartbeat = await Heartbeat.StartAsync(lease, execution.Delivery, cancellationToken).ConfigureAwait(false);
        var context = new JobContext(execution.JobId, execution.Attempt,
            received.ConsumerGroup, received.ConsumerName, key.SourceEventId);
        var classification = await InvokeHandlerAsync(handler!, context,
            received.Message!, heartbeat.CancellationToken, group.Mode, cancellationToken).ConfigureAwait(false);
        var heartbeatOutcome = await heartbeat.StopAsync().ConfigureAwait(false);
        if (heartbeatOutcome == JobHeartbeatOutcome.LeaseLost)
        {
            return Result.Ok<WorkerJobResult>(
                new WorkerJobResult.Hold(JobHoldReason.LeaseLost));
        }

        if (heartbeatOutcome == JobHeartbeatOutcome.RenewalFailed)
        {
            return Result.Ok<WorkerJobResult>(
                new WorkerJobResult.Hold(JobHoldReason.DependencyUnavailable));
        }

        if (classification is JobFailureClassification.Hold hold)
        {
            return Result.Ok<WorkerJobResult>(new WorkerJobResult.Hold(hold.Reason));
        }

        return await FinalizeLeasedAsync(key, execution, classification, cancellationToken).ConfigureAwait(false);
    }

    private async Task<Result<WorkerJobResult>> FinalizeLeasedAsync(
        JobExecutionKey key,
        WorkerJobExecution acquired,
        JobFailureClassification classification,
        CancellationToken cancellationToken)
    {
        var lease = acquired.Lease!.Value;
        return await TransactionExecutor.ExecuteAsync<WorkerJobResult>(async token =>
        {
            var read = await JobExecutions.ReadAsync(key, token).ConfigureAwait(false);
            if (read.IsFailed)
            {
                return Result.Fail<WorkerJobResult>(read.Errors);
            }

            var current = read.Value.Execution;
            if (current?.Status != JobExecutionStatus.Processing || current.Lease != lease
                || read.Value.ObservedAt >= current.LeaseExpiresAt)
            {
                return Result.Ok<WorkerJobResult>(
                    new WorkerJobResult.Hold(JobHoldReason.LeaseLost));
            }

            JobCompletion completion = classification switch
            {
                JobFailureClassification.Succeeded success =>
                    new JobCompletion.Succeeded(lease, success.Outcome.ResultJson),
                JobFailureClassification.Failed failure =>
                    new JobCompletion.Failed(lease, Guid.CreateVersion7(read.Value.ObservedAt), failure.ErrorCode),
                _ => throw new InvalidOperationException("A terminal handler outcome is required."),
            };
            var finished = await JobExecutions.TryFinishAsync(completion, token).ConfigureAwait(false);
            if (finished.IsFailed)
            {
                return Result.Fail<WorkerJobResult>(finished.Errors);
            }

            if (finished.Value is null)
            {
                return Result.Ok<WorkerJobResult>(
                    new WorkerJobResult.Hold(JobHoldReason.LeaseLost));
            }

            WorkerJobResult result = classification is JobFailureClassification.Succeeded successOutcome
                ? new WorkerJobResult.Ack(JobAckReason.Succeeded, successOutcome.Outcome.Notice)
                : DeadLetter(finished.Value);
            return Result.Ok(result);
        }, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    private async Task<Result<WorkerJobResult>> ExecuteTransactionalAsync(
        ReceivedJobMessage received, CancellationToken cancellationToken)
    {
        var key = new JobExecutionKey(received.EventId!.Value, received.ConsumerGroup);
        HandlerRollbackError? intentionalRollback = null;
        TransactionalFailure? failureToRecord = null;
        var executed = await TransactionExecutor.ExecuteAsync<WorkerJobResult>(async token =>
        {
            var read = await JobExecutions.LockAndReadAsync(key, token).ConfigureAwait(false);
            if (read.IsFailed)
            {
                return Result.Fail<WorkerJobResult>(read.Errors);
            }

            if (ExistingResult(read.Value.Execution, read.Value.ObservedAt) is { } existing)
            {
                return Result.Ok(existing);
            }

            if (read.Value.Execution is not null)
            {
                return Result.Ok<WorkerJobResult>(
                    new WorkerJobResult.Hold(JobHoldReason.Contention));
            }

            var handler = Handlers.Find(received.ConsumerGroup, received.EventType!);
            var contractError = JobFailurePolicy.CheckContract(
                handler, key.SourceEventId, received.EventType!, received.Message);
            var startedAt = Clock.UtcNow;
            var jobId = Guid.CreateVersion7(startedAt);
            var delivery = new JobDelivery(key, received.SourceMessageId, received.ConsumerName,
                received.EventType!, handler?.ContractVersion ?? 1);
            if (contractError is not null)
            {
                var invalid = WorkerJobExecution.RecordTransactional(
                    delivery, jobId, startedAt, Clock.UtcNow, errorCode: contractError);
                if (invalid.IsFailed)
                {
                    return Result.Fail<WorkerJobResult>(invalid.Errors);
                }

                return await StageAndSaveAsync(invalid.Value, DeadLetter(invalid.Value), token).ConfigureAwait(false);
            }

            var context = new JobContext(jobId, 1, received.ConsumerGroup,
                received.ConsumerName, key.SourceEventId);
            var classification = await InvokeHandlerAsync(handler!, context, received.Message!,
                token, JobMode.Transactional, cancellationToken).ConfigureAwait(false);
            if (classification is JobFailureClassification.Succeeded success)
            {
                var succeeded = WorkerJobExecution.RecordTransactional(delivery, jobId, startedAt,
                    Clock.UtcNow, success.Outcome.ResultJson);
                if (succeeded.IsFailed)
                {
                    return Result.Fail<WorkerJobResult>(succeeded.Errors);
                }

                return await StageAndSaveAsync(succeeded.Value,
                    new WorkerJobResult.Ack(JobAckReason.Succeeded, success.Outcome.Notice),
                    token).ConfigureAwait(false);
            }

            if (classification is JobFailureClassification.Failed failure)
            {
                failureToRecord = new TransactionalFailure(delivery, jobId, startedAt, failure.ErrorCode);
            }

            intentionalRollback = new HandlerRollbackError(classification);
            return Result.Fail<WorkerJobResult>(intentionalRollback);
        }, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (executed.IsSuccess)
        {
            return executed;
        }

        if (intentionalRollback is null
            || executed.Errors.All(error => !ReferenceEquals(error, intentionalRollback)))
        {
            return Result.Fail<WorkerJobResult>(executed.Errors);
        }

        if (intentionalRollback.Classification is JobFailureClassification.Hold hold)
        {
            return Result.Ok<WorkerJobResult>(new WorkerJobResult.Hold(hold.Reason));
        }

        return await RecordTransactionalFailureAsync(key, failureToRecord!, cancellationToken).ConfigureAwait(false);
    }

    private async Task<Result<WorkerJobResult>> RecordTransactionalFailureAsync(
        JobExecutionKey key, TransactionalFailure failure, CancellationToken cancellationToken)
    {
        return await TransactionExecutor.ExecuteAsync<WorkerJobResult>(async token =>
        {
            var read = await JobExecutions.LockAndReadAsync(key, token).ConfigureAwait(false);
            if (read.IsFailed)
            {
                return Result.Fail<WorkerJobResult>(read.Errors);
            }

            if (ExistingResult(read.Value.Execution, read.Value.ObservedAt) is { } existing)
            {
                return Result.Ok(existing);
            }

            if (read.Value.Execution is not null)
            {
                return Result.Ok<WorkerJobResult>(
                    new WorkerJobResult.Hold(JobHoldReason.Contention));
            }

            var failed = WorkerJobExecution.RecordTransactional(failure.Delivery, failure.JobId,
                failure.StartedAt, Clock.UtcNow, errorCode: failure.ErrorCode);
            if (failed.IsFailed)
            {
                return Result.Fail<WorkerJobResult>(failed.Errors);
            }

            return await StageAndSaveAsync(failed.Value, DeadLetter(failed.Value), token).ConfigureAwait(false);
        }, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    private async Task<Result<WorkerJobResult>> StageAndSaveAsync(
        WorkerJobExecution execution,
        WorkerJobResult result,
        CancellationToken cancellationToken)
    {
        var staged = await JobExecutions.StageOutcomeAsync(execution, cancellationToken).ConfigureAwait(false);
        if (staged.IsFailed)
        {
            return Result.Fail<WorkerJobResult>(staged.Errors);
        }

        var saved = await UnitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return saved.IsSuccess
            ? Result.Ok(result)
            : Result.Fail<WorkerJobResult>(saved.Errors);
    }

    private static async Task<JobFailureClassification> InvokeHandlerAsync(
        IJobHandler handler,
        JobContext context,
        StreamEvent message,
        CancellationToken handlerToken,
        JobMode mode,
        CancellationToken hostToken)
    {
        try
        {
            var result = await handler.HandleAsync(context, message, handlerToken).ConfigureAwait(false);
            return JobFailurePolicy.Classify(result, mode);
        }
        catch (Exception exception)
        {
            return JobFailurePolicy.Classify(exception, hostToken);
        }
    }

    private static WorkerJobResult? ExistingResult(
        WorkerJobExecution? history, DateTimeOffset observedAt) =>
        JobExecutionPolicy.Evaluate(history, observedAt) switch
        {
            JobExecutionDisposition.Acquire => null,
            JobExecutionDisposition.AlreadyCompleted =>
                new WorkerJobResult.Ack(JobAckReason.AlreadyCompleted),
            JobExecutionDisposition.WriteDeadLetter => DeadLetter(history!),
            JobExecutionDisposition.LeaseActive => new WorkerJobResult.Hold(JobHoldReason.LeaseActive),
            _ => throw new ArgumentOutOfRangeException(),
        };

    private static WorkerJobResult DeadLetter(WorkerJobExecution history) =>
        new WorkerJobResult.WriteDeadLetter(new JobFailure(history.Key, history.JobId,
            history.Attempt, history.FailureId!.Value, history.CompletedAt!.Value,
            history.LastErrorCode!, history.Delivery.SourceMessageId));

    private sealed record LeaseAcquisition(
        WorkerJobExecution? Execution,
        WorkerJobResult? Result,
        IJobHandler? Handler)
    {
        public static LeaseAcquisition Acquired(WorkerJobExecution execution, IJobHandler? handler) =>
            new(execution, null, handler);

        public static LeaseAcquisition Completed(WorkerJobResult result) =>
            new(null, result, null);
    }

    private sealed record TransactionalFailure(
        JobDelivery Delivery, Guid JobId, DateTimeOffset StartedAt, string ErrorCode);

    private sealed class HandlerRollbackError(JobFailureClassification classification)
        : Error("The handler outcome requires a transaction rollback.")
    {
        public JobFailureClassification Classification { get; } = classification;
    }
}
