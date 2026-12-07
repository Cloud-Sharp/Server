using CloudSharp.Core.Abstractions.Auth;
using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using CloudSharp.Core.Abstractions.Persistence.Spaces;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.Domain.ShareLinks;
using FluentResults;
using CloudSharp.Core.UseCases.Shares.Dtos;

namespace CloudSharp.Core.UseCases.Shares.PolicyUpdates;

public sealed class UpdateShareLinkUseCase : IUseCase<UpdateShareLinkCommand, ShareLinkResultDto>
{
    private IContentTreeLock TreeLock { get; } = null!;
    private ISpaceAuthorizationReader SpaceReader { get; } = null!;
    private IShareLinkReader Reader { get; } = null!;
    private IPasswordHasher PasswordHasher { get; } = null!;
    private IShareLinkWriter Writer { get; } = null!;
    private IShareLinkEventWriter Events { get; } = null!;
    private IUnitOfWork UnitOfWork { get; } = null!;
    private ITransactionExecutor TransactionExecutor { get; } = null!;
    private IClock Clock { get; }

    public UpdateShareLinkUseCase(IClock clock) => Clock = clock;

    public UpdateShareLinkUseCase(
        IContentTreeLock treeLock,
        ISpaceAuthorizationReader spaceReader,
        IShareLinkReader reader,
        IPasswordHasher passwordHasher,
        IShareLinkWriter writer,
        IShareLinkEventWriter events,
        IUnitOfWork unitOfWork,
        ITransactionExecutor transactionExecutor,
        IClock clock)
    {
        TreeLock = treeLock;
        SpaceReader = spaceReader;
        Reader = reader;
        PasswordHasher = passwordHasher;
        Writer = writer;
        Events = events;
        UnitOfWork = unitOfWork;
        TransactionExecutor = transactionExecutor;
        Clock = clock;
    }

    public async Task<Result<ShareLinkResultDto>> ExecuteAsync(
        UpdateShareLinkCommand input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        var validation = new UpdateShareLinkCommandValidator(Clock).Validate(input);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<ShareLinkResultDto>();
        }

        if (TreeLock is null || SpaceReader is null || Reader is null || PasswordHasher is null || Writer is null
            || Events is null || UnitOfWork is null || TransactionExecutor is null || Clock is null)
        {
            return Result.Fail<ShareLinkResultDto>(CommonError.DependencyUnavailable());
        }

        var newPasswordHash = input.PasswordChange is SharePasswordChange.Set set ? PasswordHasher.Hash(set.Value) : null;
        return await TransactionExecutor.ExecuteAsync(
            ct => UpdateInTransactionAsync(input, newPasswordHash, ct),
            cancellationToken: cancellationToken);
    }

    private async Task<Result<ShareLinkResultDto>> UpdateInTransactionAsync(
        UpdateShareLinkCommand input,
        string? newPasswordHash,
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

        // 변경 객체의 생략은 현재 값을 유지하고, 객체 안의 null은 제목·만료·한도를 없앤다.
        var policy = link.Policy with
        {
            Title = input.TitleChange is null ? link.Policy.Title : input.TitleChange.Value,
            ExpiresAt = input.ExpiresAtChange is null ? link.Policy.ExpiresAt : input.ExpiresAtChange.Value,
            AllowPreview = input.AllowPreview ?? link.Policy.AllowPreview,
            AllowDownload = input.AllowDownload ?? link.Policy.AllowDownload,
            MaxDownloadCount = input.MaxDownloadCountChange is null
                ? link.Policy.MaxDownloadCount
                : input.MaxDownloadCountChange.Value,
        };

        if (policy.MaxDownloadCount is { } limit && limit < link.DownloadCompletedCount)
        {
            return Result.Fail<ShareLinkResultDto>(ShareLinkError.DownloadLimitTooSmall());
        }

        var permissionResult = ShareLinkUseCaseSupport.ConfirmPolicyWithinPermissions(input.Mount, policy);
        if (permissionResult.IsFailed)
        {
            return Result.Fail<ShareLinkResultDto>(permissionResult.Errors);
        }

        var removePassword = input.PasswordChange is SharePasswordChange.Remove;
        var updateResult = link.UpdatePolicy(policy, now, newPasswordHash, removePassword);
        if (updateResult.IsFailed)
        {
            return ShareLinkUseCaseSupport.TranslateDomainFailure<ShareLinkResultDto>(updateResult.Errors);
        }

        if (link.Version != observedVersion)
        {
            var writeResult = await Writer!.UpdateAsync(link, observedVersion, cancellationToken);
            if (writeResult.IsFailed)
            {
                return Result.Fail<ShareLinkResultDto>(writeResult.Errors);
            }

            var eventResult = await Events!.AddAsync(ShareLinkEventKind.ShareLinkUpdated, link.PublicId, cancellationToken);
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
