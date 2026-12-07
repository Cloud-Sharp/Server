using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.Domain.ShareLinks;
using FluentResults;
using CloudSharp.Core.UseCases.Shares.Dtos;

namespace CloudSharp.Core.UseCases.Shares.Revocations;

public sealed class RevokeShareLinkUseCase : IUseCase<RevokeShareLinkCommand, RevokeShareLinkResultDto>
{
    private IShareLinkReader Reader { get; } = null!;
    private IShareLinkWriter Writer { get; } = null!;
    private IShareLinkEventWriter Events { get; } = null!;
    private IUnitOfWork UnitOfWork { get; } = null!;
    private ITransactionExecutor TransactionExecutor { get; } = null!;
    private IClock Clock { get; } = null!;

    public RevokeShareLinkUseCase() { }

    public RevokeShareLinkUseCase(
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

    public async Task<Result<RevokeShareLinkResultDto>> ExecuteAsync(
        RevokeShareLinkCommand input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        var validation = new RevokeShareLinkCommandValidator().Validate(input);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<RevokeShareLinkResultDto>();
        }

        if (Reader is null || Writer is null || Events is null || UnitOfWork is null
            || TransactionExecutor is null || Clock is null)
        {
            return Result.Fail<RevokeShareLinkResultDto>(CommonError.DependencyUnavailable());
        }

        // 보관된 Space·Mount에서도 폐기할 수 있으므로 Mount를 잠그지 않는다.
        return await TransactionExecutor.ExecuteAsync(ct => RevokeInTransactionAsync(input, ct),
            cancellationToken: cancellationToken);
    }

    private async Task<Result<RevokeShareLinkResultDto>> RevokeInTransactionAsync(
        RevokeShareLinkCommand input,
        CancellationToken cancellationToken)
    {
        var readResult = await Reader!.ReadAsync(input.Mount.MountId, input.ShareLinkPublicId, cancellationToken);
        if (readResult.IsFailed)
        {
            return Result.Fail<RevokeShareLinkResultDto>(readResult.Errors);
        }

        var visibleResult = ShareLinkUseCaseSupport.RequireInMount(readResult.Value, input.Mount, input.ShareLinkPublicId);
        if (visibleResult.IsFailed)
        {
            return Result.Fail<RevokeShareLinkResultDto>(visibleResult.Errors);
        }

        var snapshot = visibleResult.Value;
        var link = snapshot.Link;
        var observedVersion = link.Version;
        var now = Clock!.UtcNow;

        // 끝난 링크의 폐기는 되돌릴 수 없는 상태이므로 버전과 관계없이 현재 버전으로 성공한다.
        if (link.GetEffectiveStatus(now) is ShareLinkStatus.Revoked or ShareLinkStatus.Expired)
        {
            return Result.Ok(new RevokeShareLinkResultDto(observedVersion));
        }

        if (observedVersion != input.ExpectedVersion)
        {
            return Result.Fail<RevokeShareLinkResultDto>(CommonError.PreconditionFailed());
        }

        var revokeResult = link.Revoke(now);
        if (revokeResult.IsFailed)
        {
            return ShareLinkUseCaseSupport.TranslateDomainFailure<RevokeShareLinkResultDto>(revokeResult.Errors);
        }

        var writeResult = await Writer!.UpdateAsync(link, observedVersion, cancellationToken);
        if (writeResult.IsFailed)
        {
            return Result.Fail<RevokeShareLinkResultDto>(writeResult.Errors);
        }

        var eventResult = await Events!.AddAsync(ShareLinkEventKind.ShareLinkRevoked, link.PublicId, cancellationToken);
        if (eventResult.IsFailed)
        {
            return Result.Fail<RevokeShareLinkResultDto>(eventResult.Errors);
        }

        var saveResult = await UnitOfWork!.SaveChangesAsync(cancellationToken);
        if (saveResult.IsFailed)
        {
            return Result.Fail<RevokeShareLinkResultDto>(saveResult.Errors);
        }

        return Result.Ok(new RevokeShareLinkResultDto(link.Version));
    }
}
