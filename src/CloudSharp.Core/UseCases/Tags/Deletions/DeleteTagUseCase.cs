using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Tags.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Tags.Deletions;

public sealed class DeleteTagUseCase : IUseCase<DeleteTagCommand, DeleteTagResultDto>
{
    public Task<Result<DeleteTagResultDto>> ExecuteAsync(
        DeleteTagCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = new DeleteTagCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<DeleteTagResultDto>());
        }

        throw new NotImplementedException();
    }
}
