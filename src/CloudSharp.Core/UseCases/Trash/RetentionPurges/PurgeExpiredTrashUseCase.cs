using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Trash.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Trash.RetentionPurges;

public sealed class PurgeExpiredTrashUseCase : IUseCase<PurgeExpiredTrashCommand, PurgeExpiredTrashResultDto>
{
    public Task<Result<PurgeExpiredTrashResultDto>> ExecuteAsync(
        PurgeExpiredTrashCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = new PurgeExpiredTrashCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<PurgeExpiredTrashResultDto>());
        }

        throw new NotImplementedException();
    }
}
