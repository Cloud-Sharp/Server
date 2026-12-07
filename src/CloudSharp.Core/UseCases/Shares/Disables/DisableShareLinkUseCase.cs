using FluentResults;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Shares.Dtos;

namespace CloudSharp.Core.UseCases.Shares.Disables;

public sealed class DisableShareLinkUseCase : IUseCase<DisableShareLinkCommand, ShareLinkResultDto>
{
    public Task<Result<ShareLinkResultDto>> ExecuteAsync(
        DisableShareLinkCommand input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        var validation = new DisableShareLinkCommandValidator().Validate(input);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<ShareLinkResultDto>());
        }

        throw new NotImplementedException();
    }
}
