using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Common.Time;
using FluentResults;
using CloudSharp.Core.UseCases.Shares.Dtos;

namespace CloudSharp.Core.UseCases.Shares.Disables;

public sealed class DisableShareLinkUseCase : IUseCase<DisableShareLinkCommand, ShareLinkResultDto>
{
    private IShareLinkReader Reader { get; } = null!;
    private IShareLinkWriter Writer { get; } = null!;
    private IShareLinkEventWriter Events { get; } = null!;
    private IUnitOfWork UnitOfWork { get; } = null!;
    private ITransactionExecutor TransactionExecutor { get; } = null!;
    private IClock Clock { get; } = null!;

    public DisableShareLinkUseCase() { }

    public DisableShareLinkUseCase(
        IShareLinkReader reader,
        IShareLinkWriter writer,
        IShareLinkEventWriter events,
        IUnitOfWork unitOfWork,
        ITransactionExecutor transactionExecutor,
        IClock clock)
    {
        Reader = reader;
        Writer = writer;
        Events = events;
        UnitOfWork = unitOfWork;
        TransactionExecutor = transactionExecutor;
        Clock = clock;
    }

    public async Task<Result<ShareLinkResultDto>> ExecuteAsync(
        DisableShareLinkCommand input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        var validation = new DisableShareLinkCommandValidator().Validate(input);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<ShareLinkResultDto>();
        }

        if (Reader is null || Writer is null || Events is null || UnitOfWork is null
            || TransactionExecutor is null || Clock is null)
        {
            return Result.Fail<ShareLinkResultDto>(CommonError.DependencyUnavailable());
        }

        // 보관된 Space·Mount에서도 노출을 줄일 수 있으므로 Mount를 잠그지 않고 링크 버전으로만 경합을 막는다.
        return await TransactionExecutor.ExecuteAsync(ct => DisableInTransactionAsync(input, ct),
            cancellationToken: cancellationToken);
    }

    private async Task<Result<ShareLinkResultDto>> DisableInTransactionAsync(
        DisableShareLinkCommand input,
        CancellationToken cancellationToken)
    {
        var readResult = await Reader!.ReadAsync(input.Mount.MountId, input.ShareLinkPublicId, cancellationToken);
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
        var link = snapshot.Link;
        var observedVersion = link.Version;
        if (observedVersion != input.ExpectedVersion)
        {
            return Result.Fail<ShareLinkResultDto>(CommonError.PreconditionFailed());
        }

        var now = Clock!.UtcNow;
        var disableResult = link.Disable(now);
        if (disableResult.IsFailed)
        {
            return ShareLinkUseCaseSupport.TranslateDomainFailure<ShareLinkResultDto>(disableResult.Errors);
        }

        if (link.Version != observedVersion)
        {
            var writeResult = await Writer!.UpdateAsync(link, observedVersion, cancellationToken);
            if (writeResult.IsFailed)
            {
                return Result.Fail<ShareLinkResultDto>(writeResult.Errors);
            }

            var eventResult = await Events!.AddAsync(ShareLinkEventKind.ShareLinkDisabled, link.PublicId, cancellationToken);
            if (eventResult.IsFailed)
            {
                return Result.Fail<ShareLinkResultDto>(eventResult.Errors);
            }

            var saveResult = await UnitOfWork!.SaveChangesAsync(cancellationToken);
            if (saveResult.IsFailed)
            {
                return Result.Fail<ShareLinkResultDto>(saveResult.Errors);
            }
        }

        return Result.Ok(ShareLinkUseCaseSupport.ToResult(link, snapshot, now));
    }
}
