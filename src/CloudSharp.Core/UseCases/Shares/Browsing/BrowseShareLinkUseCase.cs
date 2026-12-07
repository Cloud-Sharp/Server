using FluentResults;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Shares.Dtos;

namespace CloudSharp.Core.UseCases.Shares.Browsing;

public sealed class BrowseShareLinkUseCase : IUseCase<BrowseShareLinkQuery, PublicShareFolderPageDto>
{
    public Task<Result<PublicShareFolderPageDto>> ExecuteAsync(
        BrowseShareLinkQuery input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        var validation = new BrowseShareLinkQueryValidator().Validate(input);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<PublicShareFolderPageDto>());
        }

        throw new NotImplementedException();
    }
}
