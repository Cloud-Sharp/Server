using FluentResults;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Shares.Dtos;

namespace CloudSharp.Core.UseCases.Shares.Revocations;

public sealed class RevokeShareLinkUseCase : IUseCase<RevokeShareLinkCommand, RevokeShareLinkResultDto>
{
    public Task<Result<RevokeShareLinkResultDto>> ExecuteAsync(
        RevokeShareLinkCommand input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        var validation = new RevokeShareLinkCommandValidator().Validate(input);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<RevokeShareLinkResultDto>());
        }

        throw new NotImplementedException();
    }
}
