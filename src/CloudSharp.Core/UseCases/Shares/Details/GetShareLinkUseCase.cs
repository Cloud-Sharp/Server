using FluentResults;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Shares.Dtos;

namespace CloudSharp.Core.UseCases.Shares.Details;

public sealed class GetShareLinkUseCase : IUseCase<GetShareLinkQuery, ShareLinkResultDto>
{
    public Task<Result<ShareLinkResultDto>> ExecuteAsync(
        GetShareLinkQuery input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        var validation = new GetShareLinkQueryValidator().Validate(input);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<ShareLinkResultDto>());
        }

        throw new NotImplementedException();
    }
}
