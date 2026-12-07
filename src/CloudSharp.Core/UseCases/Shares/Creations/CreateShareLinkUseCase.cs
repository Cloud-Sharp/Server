using FluentResults;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.UseCases.Shares.Dtos;

namespace CloudSharp.Core.UseCases.Shares.Creations;

public sealed class CreateShareLinkUseCase(IClock clock) : IUseCase<CreateShareLinkCommand, CreateShareLinkResultDto>
{
    public Task<Result<CreateShareLinkResultDto>> ExecuteAsync(
        CreateShareLinkCommand input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        var validation = new CreateShareLinkCommandValidator(clock).Validate(input);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<CreateShareLinkResultDto>());
        }

        throw new NotImplementedException();
    }
}
