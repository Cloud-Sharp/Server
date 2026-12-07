using FluentResults;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Shares.Dtos;

namespace CloudSharp.Core.UseCases.Shares.Activations;

public sealed class ActivateShareLinkUseCase : IUseCase<ActivateShareLinkCommand, ShareLinkResultDto>
{
    public Task<Result<ShareLinkResultDto>> ExecuteAsync(
        ActivateShareLinkCommand input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        var validation = new ActivateShareLinkCommandValidator().Validate(input);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<ShareLinkResultDto>());
        }

        throw new NotImplementedException();
    }
}
