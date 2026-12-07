using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using CloudSharp.Core.Abstractions.Persistence.Spaces;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Common.Time;
using FluentResults;
using CloudSharp.Core.UseCases.Shares.Dtos;

namespace CloudSharp.Core.UseCases.Shares.Activations;

public sealed class ActivateShareLinkUseCase : IUseCase<ActivateShareLinkCommand, ShareLinkResultDto>
{
    private IContentTreeLock TreeLock { get; } = null!;
    private ISpaceAuthorizationReader SpaceReader { get; } = null!;
    private IShareLinkReader Reader { get; } = null!;
    private IShareLinkWriter Writer { get; } = null!;
    private IShareLinkEventWriter Events { get; } = null!;
    private IUnitOfWork UnitOfWork { get; } = null!;
    private ITransactionExecutor TransactionExecutor { get; } = null!;
    private IClock Clock { get; } = null!;

    public ActivateShareLinkUseCase() { }

    public ActivateShareLinkUseCase(
        IContentTreeLock treeLock,
        ISpaceAuthorizationReader spaceReader,
        IShareLinkReader reader,
        IShareLinkWriter writer,
        IShareLinkEventWriter events,
        IUnitOfWork unitOfWork,
        ITransactionExecutor transactionExecutor,
        IClock clock)
    {
        TreeLock = treeLock;
        SpaceReader = spaceReader;
        Reader = reader;
        Writer = writer;
        Events = events;
        UnitOfWork = unitOfWork;
        TransactionExecutor = transactionExecutor;
        Clock = clock;
    }

    public async Task<Result<ShareLinkResultDto>> ExecuteAsync(
        ActivateShareLinkCommand input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        var validation = new ActivateShareLinkCommandValidator().Validate(input);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<ShareLinkResultDto>();
        }

        if (TreeLock is null || SpaceReader is null || Reader is null || Writer is null || Events is null
            || UnitOfWork is null || TransactionExecutor is null || Clock is null)
        {
            return Result.Fail<ShareLinkResultDto>(CommonError.DependencyUnavailable());
        }

        // 다시 활성화는 노출을 다시 만들므로 생성·정책 변경과 같이 활성 범위와 권한 상한을 확인한다.
        return await TransactionExecutor.ExecuteAsync(ct => ActivateInTransactionAsync(input, ct),
            cancellationToken: cancellationToken);
    }

    private async Task<Result<ShareLinkResultDto>> ActivateInTransactionAsync(
        ActivateShareLinkCommand input,
        CancellationToken cancellationToken)
    {
        var scopeResult = await ContentUseCaseSupport.ConfirmActiveScopeAsync(
            TreeLock!, SpaceReader!, input.Mount, ContentTreeLockMode.Shared, cancellationToken);
        if (scopeResult.IsFailed)
        {
            return Result.Fail<ShareLinkResultDto>(scopeResult.Errors);
        }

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
        var liveResult = ShareLinkUseCaseSupport.ConfirmLive(link, now);
        if (liveResult.IsFailed)
        {
            return Result.Fail<ShareLinkResultDto>(liveResult.Errors);
        }

        var permissionResult = ShareLinkUseCaseSupport.ConfirmPolicyWithinPermissions(input.Mount, link.Policy);
        if (permissionResult.IsFailed)
        {
            return Result.Fail<ShareLinkResultDto>(permissionResult.Errors);
        }

        var activateResult = link.Activate(now);
        if (activateResult.IsFailed)
        {
            return ShareLinkUseCaseSupport.TranslateDomainFailure<ShareLinkResultDto>(activateResult.Errors);
        }

        if (link.Version != observedVersion)
        {
            var writeResult = await Writer!.UpdateAsync(link, observedVersion, cancellationToken);
            if (writeResult.IsFailed)
            {
                return Result.Fail<ShareLinkResultDto>(writeResult.Errors);
            }

            var eventResult = await Events!.AddAsync(ShareLinkEventKind.ShareLinkActivated, link.PublicId, cancellationToken);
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
