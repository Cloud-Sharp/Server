using FluentResults;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Shares.Dtos;

namespace CloudSharp.Core.UseCases.Shares.Verifications;

public sealed class VerifyShareLinkUseCase : IUseCase<VerifyShareLinkQuery, PublicShareDto>
{
    public Task<Result<PublicShareDto>> ExecuteAsync(
        VerifyShareLinkQuery input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        var validation = new VerifyShareLinkQueryValidator().Validate(input);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<PublicShareDto>());
        }

        throw new NotImplementedException();
    }
}
