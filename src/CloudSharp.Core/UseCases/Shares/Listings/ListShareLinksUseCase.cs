using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.Domain.ShareLinks;
using FluentResults;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Shares.Dtos;

namespace CloudSharp.Core.UseCases.Shares.Listings;

public sealed class ListShareLinksUseCase : IUseCase<ListShareLinksQuery, ShareLinkPageDto>
{
    private IShareLinkListReader Reader { get; } = null!;
    private IClock Clock { get; } = null!;

    public ListShareLinksUseCase() { }

    public ListShareLinksUseCase(
        IShareLinkListReader reader,
        IClock clock)
    {
        Reader = reader;
        Clock = clock;
    }

    public async Task<Result<ShareLinkPageDto>> ExecuteAsync(
        ListShareLinksQuery input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        var validation = new ListShareLinksQueryValidator().Validate(input);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<ShareLinkPageDto>();
        }

        if (Reader is null || Clock is null)
        {
            return Result.Fail<ShareLinkPageDto>(CommonError.DependencyUnavailable());
        }

        var now = Clock.UtcNow;
        var criteria = new ShareLinkListCriteria(
            input.Mount.MountId,
            now,
            input.Statuses ?? [ShareLinkStatus.Active, ShareLinkStatus.Disabled],
            input.TargetPublicId,
            input.CreatedByMe ? input.Mount.Space.UserId : null,
            input.Cursor,
            input.Limit,
            input.Descending);
        var pageResult = await Reader.ReadPageAsync(criteria, cancellationToken);
        if (pageResult.IsFailed)
        {
            return Result.Fail<ShareLinkPageDto>(pageResult.Errors);
        }

        var page = pageResult.Value;
        var items = page.Items
            .Select(item => ShareLinkUseCaseSupport.ToDto(
                item.Link, item.Target, item.CreatedByPublicId, item.CreatedByDisplayName, now))
            .ToArray();
        return Result.Ok(new ShareLinkPageDto(items, page.NextCursor));
    }
}
