using CloudSharp.Core.Abstractions.Persistence.Workers;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Workers.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Workers.LeaseRenewals;

public sealed class RenewJobLeaseUseCase : IUseCase<RenewJobLeaseCommand, RenewJobLeaseResultDto>
{
    private IJobExecutionRepository JobExecutions { get; } = null!;
    private ITransactionExecutor TransactionExecutor { get; } = null!;

    public RenewJobLeaseUseCase() { }

    internal RenewJobLeaseUseCase(
        IJobExecutionRepository jobExecutions,
        ITransactionExecutor transactionExecutor)
    {
        JobExecutions = jobExecutions;
        TransactionExecutor = transactionExecutor;
    }

    public async Task<Result<RenewJobLeaseResultDto>> ExecuteAsync(
        RenewJobLeaseCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        cancellationToken.ThrowIfCancellationRequested();

        var validation = new RenewJobLeaseCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<RenewJobLeaseResultDto>();
        }

        if (JobExecutions is null || TransactionExecutor is null)
        {
            return Result.Fail<RenewJobLeaseResultDto>(CommonError.DependencyUnavailable());
        }

        return await TransactionExecutor.ExecuteAsync<RenewJobLeaseResultDto>(async token =>
        {
            var renewed = await JobExecutions.TryRenewAsync(command.Lease, token).ConfigureAwait(false);
            if (renewed.IsFailed)
            {
                return Result.Fail<RenewJobLeaseResultDto>(renewed.Errors);
            }

            return Result.Ok(renewed.Value ? RenewJobLeaseResultDto.Renewed : RenewJobLeaseResultDto.LeaseLost);
        }, cancellationToken: cancellationToken).ConfigureAwait(false);
    }
}
