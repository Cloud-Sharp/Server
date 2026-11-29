using CloudSharp.Core.Abstractions.Persistence;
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
            || NameConflictReader is null || FolderWriter is null || UnitOfWork is null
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

                finalParentId = destination.Id;
                finalParentPublicId = destination.PublicId;
            }
            else
            {
                finalParentId = null;
                finalParentPublicId = null;
            }
        }

        var finalName = command.Name?.Value?.Trim() ?? target.Name;
        if (finalName == target.Name && finalParentId == target.ParentFolderId)
        {
            return Result.Ok(FolderUseCaseSupport.ToResult(command.Mount, targetSnapshot, finalParentPublicId));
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
        var mutationResult = target.UpdateNameAndParent(command.Name?.Value, finalParentId, Clock!.UtcNow);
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

        return Result.Ok(FolderUseCaseSupport.ToResult(command.Mount, targetSnapshot, finalParentPublicId));
    }
}
