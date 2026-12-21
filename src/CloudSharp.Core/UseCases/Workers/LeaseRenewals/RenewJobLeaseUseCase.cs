using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Workers.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Workers.LeaseRenewals;

public sealed class RenewJobLeaseUseCase : IUseCase<RenewJobLeaseCommand, RenewJobLeaseResultDto>
{
    public Task<Result<RenewJobLeaseResultDto>> ExecuteAsync(
        RenewJobLeaseCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        cancellationToken.ThrowIfCancellationRequested();

        var validation = new RenewJobLeaseCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<RenewJobLeaseResultDto>());
        }

        throw new NotImplementedException();
    }
}
