using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Tags.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Tags.MetadataUpdates;

public sealed class UpdateTagUseCase : IUseCase<UpdateTagCommand, TagResultDto>
{
    public Task<Result<TagResultDto>> ExecuteAsync(
        UpdateTagCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = new UpdateTagCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<TagResultDto>());
        }

        throw new NotImplementedException();
    }
}
