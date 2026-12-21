using CloudSharp.Core.Abstractions.Persistence.Workers;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Workers.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Workers.DeadLetterConfirmations;

public sealed class ConfirmJobDeadLetterUseCase : IUseCase<ConfirmJobDeadLetterCommand, ConfirmJobDeadLetterResultDto>
{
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

    public Task<Result<ConfirmJobDeadLetterResultDto>> ExecuteAsync(
        ConfirmJobDeadLetterCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        cancellationToken.ThrowIfCancellationRequested();

        var validation = new ConfirmJobDeadLetterCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<ConfirmJobDeadLetterResultDto>());
        }

        throw new NotImplementedException();
    }
}
