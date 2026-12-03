using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Trash.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Trash.Cleanups;

public sealed class CleanupPurgedContentUseCase : IUseCase<CleanupPurgedContentCommand, CleanupPurgedContentResultDto>
{
    public Task<Result<CleanupPurgedContentResultDto>> ExecuteAsync(
        CleanupPurgedContentCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = new CleanupPurgedContentCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<CleanupPurgedContentResultDto>());
        }

        throw new NotImplementedException();
    }
}
