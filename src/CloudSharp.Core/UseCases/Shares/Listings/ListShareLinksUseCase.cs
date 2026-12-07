using FluentResults;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Shares.Dtos;

namespace CloudSharp.Core.UseCases.Shares.Listings;

public sealed class ListShareLinksUseCase : IUseCase<ListShareLinksQuery, ShareLinkPageDto>
{
    public Task<Result<ShareLinkPageDto>> ExecuteAsync(
        ListShareLinksQuery input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        var validation = new ListShareLinksQueryValidator().Validate(input);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<ShareLinkPageDto>());
        }

        throw new NotImplementedException();
    }
}
