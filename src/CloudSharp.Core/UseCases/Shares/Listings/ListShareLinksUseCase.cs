using CloudSharp.Core.Abstractions.Persistence;
using CloudSharp.Core.Common.Time;
using FluentResults;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Shares.Dtos;

namespace CloudSharp.Core.UseCases.Shares.Listings;

public sealed class ListShareLinksUseCase : IUseCase<ListShareLinksQuery, ShareLinkPageDto>
{
    private IShareLinkListReader Reader { get; } = null!;
    private IClock Clock { get; } = null!;

    public ListShareLinksUseCase() { }

    internal ListShareLinksUseCase(
        IShareLinkListReader reader,
        IClock clock)
    {
        Reader = reader;
        Clock = clock;
    }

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
