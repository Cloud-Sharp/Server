using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Tags.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Tags.Creations;

public sealed class CreateTagUseCase : IUseCase<CreateTagCommand, TagResultDto>
{
    public Task<Result<TagResultDto>> ExecuteAsync(
        CreateTagCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = new CreateTagCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<TagResultDto>());
        }

        throw new NotImplementedException();
    }
}
