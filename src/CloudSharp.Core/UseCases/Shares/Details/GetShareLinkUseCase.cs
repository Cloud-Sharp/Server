using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Time;
using FluentResults;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Shares.Dtos;

namespace CloudSharp.Core.UseCases.Shares.Details;

public sealed class GetShareLinkUseCase : IUseCase<GetShareLinkQuery, ShareLinkResultDto>
{
    private IShareLinkReader Reader { get; } = null!;
    private IClock Clock { get; } = null!;

    public GetShareLinkUseCase() { }

    public GetShareLinkUseCase(
        IShareLinkReader reader,
        IClock clock)
    {
        Reader = reader;
        Clock = clock;
    }

    public async Task<Result<ShareLinkResultDto>> ExecuteAsync(
        GetShareLinkQuery input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        var validation = new GetShareLinkQueryValidator().Validate(input);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<ShareLinkResultDto>();
        }

        if (Reader is null || Clock is null)
        {
            return Result.Fail<ShareLinkResultDto>(CommonError.DependencyUnavailable());
        }

        var readResult = await Reader.ReadAsync(input.Mount.MountId, input.ShareLinkPublicId, cancellationToken);
        if (readResult.IsFailed)
        {
            return Result.Fail<ShareLinkResultDto>(readResult.Errors);
        }

        var visibleResult = ShareLinkUseCaseSupport.RequireInMount(readResult.Value, input.Mount, input.ShareLinkPublicId);
        if (visibleResult.IsFailed)
        {
            return Result.Fail<ShareLinkResultDto>(visibleResult.Errors);
        }

        var snapshot = visibleResult.Value;
        return Result.Ok(ShareLinkUseCaseSupport.ToResult(snapshot.Link, snapshot, Clock.UtcNow));
    }
}
