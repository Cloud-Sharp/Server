using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Abstractions.Persistence.Spaces;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.UseCases.Folders.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Folders.MetadataUpdates;

public sealed class UpdateFolderUseCase : IUseCase<UpdateFolderCommand, FolderResultDto>
{
    private IContentTreeLock? TreeLock { get; }
    private ISpaceAuthorizationReader? SpaceReader { get; }
    private IFolderReader? FolderReader { get; }
    private IFolderAncestryReader? AncestryReader { get; }
    private IFolderHeightReader? HeightReader { get; }
    private IContentNameConflictReader? NameConflictReader { get; }
    private IFolderWriter? FolderWriter { get; }
    private IUnitOfWork? UnitOfWork { get; }
    private ITransactionExecutor? TransactionExecutor { get; }
    private IClock? Clock { get; }

    public UpdateFolderUseCase() { }

    public UpdateFolderUseCase(
        IContentTreeLock treeLock,
        ISpaceAuthorizationReader spaceReader,
        IFolderReader folderReader,
        IFolderAncestryReader ancestryReader,
        IFolderHeightReader heightReader,
        IContentNameConflictReader nameConflictReader,
        IFolderWriter folderWriter,
        IUnitOfWork unitOfWork,
        ITransactionExecutor transactionExecutor,
        IClock clock)
    {
        TreeLock = treeLock;
        SpaceReader = spaceReader;
        FolderReader = folderReader;
        AncestryReader = ancestryReader;
        HeightReader = heightReader;
        NameConflictReader = nameConflictReader;
        FolderWriter = folderWriter;
        UnitOfWork = unitOfWork;
        TransactionExecutor = transactionExecutor;
        Clock = clock;
    }

    public async Task<Result<FolderResultDto>> ExecuteAsync(
        UpdateFolderCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = new UpdateFolderCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<FolderResultDto>();
        }

        if (TreeLock is null || SpaceReader is null || FolderReader is null || AncestryReader is null
            || HeightReader is null || NameConflictReader is null || FolderWriter is null || UnitOfWork is null
            || TransactionExecutor is null || Clock is null)
        {
            return Result.Fail<FolderResultDto>(CommonError.DependencyUnavailable());
        }

        return await TransactionExecutor.ExecuteAsync(
            ct => ExecuteInTransactionAsync(command, ct),
            cancellationToken: cancellationToken);
    }

    private async Task<Result<FolderResultDto>> ExecuteInTransactionAsync(
        UpdateFolderCommand command,
        CancellationToken cancellationToken)
    {
        var lockMode = command.ParentFolderPublicId is null
            ? ContentTreeLockMode.Shared
            : ContentTreeLockMode.Exclusive;
        var scopeResult = await FolderUseCaseSupport.ConfirmActiveScopeAsync(
            TreeLock!,
            SpaceReader!,
            command.Mount,
            lockMode,
            cancellationToken);
        if (scopeResult.IsFailed)
        {
            return Result.Fail<FolderResultDto>(scopeResult.Errors);
        }

        var targetReadResult = await FolderReader!.ReadAsync(
            command.Mount.MountId,
            command.FolderPublicId,
            cancellationToken);
        if (targetReadResult.IsFailed)
        {
            return Result.Fail<FolderResultDto>(targetReadResult.Errors);
        }

        var targetVisibleResult = FolderUseCaseSupport.RequireVisible(
            targetReadResult.Value,
            command.Mount,
            command.FolderPublicId);
        if (targetVisibleResult.IsFailed)
        {
            return Result.Fail<FolderResultDto>(targetVisibleResult.Errors);
        }

        var targetSnapshot = targetVisibleResult.Value;
        var target = targetSnapshot.Folder;
        if (target.Version != command.ExpectedVersion)
        {
            return Result.Fail<FolderResultDto>(CommonError.PreconditionFailed());
        }

        var targetAncestryResult = await FolderUseCaseSupport.ReadActiveAncestryAsync(
            AncestryReader!,
            command.Mount,
            target.Id,
            cancellationToken);
        if (targetAncestryResult.IsFailed)
        {
            return Result.Fail<FolderResultDto>(targetAncestryResult.Errors);
        }

        var finalParentId = target.ParentFolderId;
        var finalParentPublicId = targetSnapshot.ParentFolderPublicId;
        IEnumerable<FolderAncestor> finalParentChain = targetAncestryResult.Value.Skip(1);
        if (command.ParentFolderPublicId is { } parentChange)
        {
            if (parentChange.Value is { } destinationPublicId)
            {
                var destinationReadResult = await FolderReader.ReadAsync(
                    command.Mount.MountId,
                    destinationPublicId,
                    cancellationToken);
                if (destinationReadResult.IsFailed)
                {
                    return Result.Fail<FolderResultDto>(destinationReadResult.Errors);
                }

                var destinationVisibleResult = FolderUseCaseSupport.RequireVisible(
                    destinationReadResult.Value,
                    command.Mount,
                    destinationPublicId);
                if (destinationVisibleResult.IsFailed)
                {
                    return Result.Fail<FolderResultDto>(destinationVisibleResult.Errors);
                }

                var destination = destinationVisibleResult.Value.Folder;
                var destinationAncestryResult = await FolderUseCaseSupport.ReadActiveAncestryAsync(
                    AncestryReader!,
                    command.Mount,
                    destination.Id,
                    cancellationToken);
                if (destinationAncestryResult.IsFailed)
                {
                    return Result.Fail<FolderResultDto>(destinationAncestryResult.Errors);
                }

                if (destinationAncestryResult.Value.Any(ancestor => ancestor.Id == target.Id))
                {
                    return Result.Fail<FolderResultDto>(FolderUseCaseSupport.Cycle());
                }

                if (destination.Id != target.ParentFolderId)
                {
                    var depthResult = await ConfirmDepthAsync(
                        command.Mount.MountId,
                        target.Id,
                        destinationAncestryResult.Value.Count,
                        cancellationToken);
                    if (depthResult.IsFailed)
                    {
                        return Result.Fail<FolderResultDto>(depthResult.Errors);
                    }
                }

                finalParentId = destination.Id;
                finalParentPublicId = destination.PublicId;
                finalParentChain = destinationAncestryResult.Value;
            }
            else
            {
                finalParentId = null;
                finalParentPublicId = null;
                finalParentChain = [];
            }
        }

        var finalName = command.Name?.Value?.Trim() ?? target.Name;
        if (finalName == target.Name && finalParentId == target.ParentFolderId)
        {
            return Result.Ok(FolderUseCaseSupport.ToResult(
                command.Mount,
                targetSnapshot,
                finalParentPublicId,
                ContentUseCaseSupport.ToAncestors(finalParentChain)));
        }

        var conflictResult = await NameConflictReader!.ExistsAsync(
            command.Mount.MountId,
            finalParentId,
            finalName.ToUpperInvariant(),
            target.Id,
            cancellationToken);
        if (conflictResult.IsFailed)
        {
            return Result.Fail<FolderResultDto>(conflictResult.Errors);
        }

        if (conflictResult.Value)
        {
            return Result.Fail<FolderResultDto>(FolderUseCaseSupport.NameConflict());
        }

        var observedVersion = target.Version;
        var mutationResult = target.UpdateNameAndParent(command.Name?.Value, finalParentId, Clock!.UtcNow,
            new(command.Mount.Space.SpacePublicId, command.Mount.MountPublicId));
        if (mutationResult.IsFailed)
        {
            return FolderUseCaseSupport.TranslateDomainFailure<FolderResultDto>(mutationResult.Errors);
        }

        var updateResult = await FolderWriter!.UpdateAsync(target, observedVersion, cancellationToken);
        if (updateResult.IsFailed)
        {
            return FolderUseCaseSupport.TranslatePersistenceFailure<FolderResultDto>(updateResult.Errors);
        }

        var saveResult = await UnitOfWork!.SaveChangesAsync(cancellationToken);
        if (saveResult.IsFailed)
        {
            return FolderUseCaseSupport.TranslatePersistenceFailure<FolderResultDto>(saveResult.Errors);
        }

        return Result.Ok(FolderUseCaseSupport.ToResult(
            command.Mount,
            targetSnapshot,
            finalParentPublicId,
            ContentUseCaseSupport.ToAncestors(finalParentChain)));
    }

    /// <summary>
    /// 단계가 <paramref name="destinationDepth"/>인 폴더 아래로 옮긴 뒤에도 가장 깊은 하위 폴더가 상한을 넘지 않는지 확인한다.
    /// Mount 최상위나 현재 부모로 옮기면 깊이가 늘지 않으므로 호출하지 않는다.
    /// </summary>
    private async Task<Result> ConfirmDepthAsync(
        long mountId,
        long targetId,
        int destinationDepth,
        CancellationToken cancellationToken)
    {
        var allowedHeight = FolderDepthPolicy.AllowedHeightUnder(destinationDepth);
        if (allowedHeight < 1)
        {
            return Result.Fail(FolderUseCaseSupport.DepthExceeded());
        }

        var heightResult = await HeightReader!.ExceedsAsync(mountId, targetId, allowedHeight, cancellationToken);
        if (heightResult.IsFailed)
        {
            return Result.Fail(heightResult.Errors);
        }

        return heightResult.Value ? Result.Fail(FolderUseCaseSupport.DepthExceeded()) : Result.Ok();
    }
}
