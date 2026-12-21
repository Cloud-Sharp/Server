using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Workers.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Workers.DeadLetterConfirmations;

public sealed class ConfirmJobDeadLetterUseCase : IUseCase<ConfirmJobDeadLetterCommand, ConfirmJobDeadLetterResultDto>
{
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
