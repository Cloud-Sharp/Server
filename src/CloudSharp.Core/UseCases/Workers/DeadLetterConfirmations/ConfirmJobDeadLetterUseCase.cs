using CloudSharp.Core.Abstractions.Persistence.Workers;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Workers;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Workers.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Workers.DeadLetterConfirmations;

public sealed class ConfirmJobDeadLetterUseCase : IUseCase<ConfirmJobDeadLetterCommand, ConfirmJobDeadLetterResultDto>
{
    private static readonly IError NotConfirmed = new Error("The dead-letter confirmation did not update a row.");

    private IJobExecutionRepository JobExecutions { get; } = null!;
    private ITransactionExecutor TransactionExecutor { get; } = null!;

    public ConfirmJobDeadLetterUseCase() { }

    internal ConfirmJobDeadLetterUseCase(
        IJobExecutionRepository jobExecutions,
        ITransactionExecutor transactionExecutor)
    {
        JobExecutions = jobExecutions;
        TransactionExecutor = transactionExecutor;
    }

    public async Task<Result<ConfirmJobDeadLetterResultDto>> ExecuteAsync(
        ConfirmJobDeadLetterCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        cancellationToken.ThrowIfCancellationRequested();

        var validation = new ConfirmJobDeadLetterCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<ConfirmJobDeadLetterResultDto>();
        }

        if (JobExecutions is null || TransactionExecutor is null)
        {
            return Result.Fail<ConfirmJobDeadLetterResultDto>(CommonError.DependencyUnavailable());
        }

        var read = await JobExecutions.ReadAsync(command.Key, cancellationToken).ConfigureAwait(false);
        if (read.IsFailed)
        {
            return Result.Fail<ConfirmJobDeadLetterResultDto>(read.Errors);
        }

        var history = read.Value.Execution;
        if (!Matches(history, command))
        {
            return Result.Ok(ConfirmJobDeadLetterResultDto.Hold);
        }

        if (history!.Status == JobExecutionStatus.Dead)
        {
            return Result.Ok(ConfirmJobDeadLetterResultDto.Ack);
        }

        if (history.Status != JobExecutionStatus.Failed)
        {
            return Result.Ok(ConfirmJobDeadLetterResultDto.Hold);
        }

        var confirmation = new JobDeadConfirmation(
            command.JobId, command.Attempt, command.FailureId, command.DlqMessageId);
        if (history.ConfirmDead(command.JobId, command.Attempt, command.FailureId, command.DlqMessageId).IsFailed)
        {
            return Result.Ok(ConfirmJobDeadLetterResultDto.Hold);
        }

        var confirmed = await TransactionExecutor.ExecuteAsync<ConfirmJobDeadLetterResultDto>(async token =>
        {
            var written = await JobExecutions.TryConfirmDeadAsync(confirmation, token).ConfigureAwait(false);
            if (written.IsFailed)
            {
                return Result.Fail<ConfirmJobDeadLetterResultDto>(written.Errors);
            }

            return written.Value
                ? Result.Ok(ConfirmJobDeadLetterResultDto.Ack)
                : Result.Fail<ConfirmJobDeadLetterResultDto>(NotConfirmed);
        }, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (confirmed.IsSuccess || confirmed.Errors.All(error => !ReferenceEquals(error, NotConfirmed)))
        {
            return confirmed;
        }

        var reread = await JobExecutions.ReadAsync(command.Key, cancellationToken).ConfigureAwait(false);
        if (reread.IsFailed)
        {
            return Result.Fail<ConfirmJobDeadLetterResultDto>(reread.Errors);
        }

        return Result.Ok(Matches(reread.Value.Execution, command)
            && reread.Value.Execution!.Status == JobExecutionStatus.Dead
            ? ConfirmJobDeadLetterResultDto.Ack
            : ConfirmJobDeadLetterResultDto.Hold);
    }

    private static bool Matches(WorkerJobExecution? history, ConfirmJobDeadLetterCommand command) =>
        history is not null && history.JobId == command.JobId && history.Attempt == command.Attempt
        && history.FailureId == command.FailureId;
}
