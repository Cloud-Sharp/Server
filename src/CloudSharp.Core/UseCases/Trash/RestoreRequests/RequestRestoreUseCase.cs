using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Abstractions.Persistence.Spaces;
using CloudSharp.Core.Abstractions.Persistence.Trash;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.TrashOperations;
using CloudSharp.Core.UseCases.Contents.Dtos;
using CloudSharp.Core.UseCases.Folders;
using CloudSharp.Core.UseCases.Trash.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Trash.RestoreRequests;

public sealed class RequestRestoreUseCase : IUseCase<RequestRestoreCommand, TrashOperationDto>
{
    private IContentTreeLock TreeLock { get; } = null!;
    private ISpaceAuthorizationReader SpaceReader { get; } = null!;
    private IFolderReader FolderReader { get; } = null!;
    private IFileReader FileReader { get; } = null!;
    private IFolderAncestryReader AncestryReader { get; } = null!;
    private IFolderHeightReader HeightReader { get; } = null!;
    private IContentNameConflictReader NameConflictReader { get; } = null!;
    private ITrashOperationReader OperationReader { get; } = null!;
    private ITrashOperationWriter OperationWriter { get; } = null!;
    private IFolderWriter FolderWriter { get; } = null!;
    private IFileWriter FileWriter { get; } = null!;
    private ITrashOperationEventWriter EventWriter { get; } = null!;
    private IUnitOfWork UnitOfWork { get; } = null!;
    private ITransactionExecutor TransactionExecutor { get; } = null!;
    private IClock Clock { get; } = null!;

    public RequestRestoreUseCase() { }

    internal RequestRestoreUseCase(
        IContentTreeLock treeLock,
        ISpaceAuthorizationReader spaceReader,
        IFolderReader folderReader,
        IFileReader fileReader,
        IFolderAncestryReader ancestryReader,
        IFolderHeightReader heightReader,
        IContentNameConflictReader nameConflictReader,
        ITrashOperationReader operationReader,
        ITrashOperationWriter operationWriter,
        IFolderWriter folderWriter,
        IFileWriter fileWriter,
        ITrashOperationEventWriter eventWriter,
        IUnitOfWork unitOfWork,
        ITransactionExecutor transactionExecutor,
        IClock clock)
    {
        TreeLock = treeLock;
        SpaceReader = spaceReader;
        FolderReader = folderReader;
        FileReader = fileReader;
        AncestryReader = ancestryReader;
        HeightReader = heightReader;
        NameConflictReader = nameConflictReader;
        OperationReader = operationReader;
        OperationWriter = operationWriter;
        FolderWriter = folderWriter;
        FileWriter = fileWriter;
        EventWriter = eventWriter;
        UnitOfWork = unitOfWork;
        TransactionExecutor = transactionExecutor;
        Clock = clock;
    }

    public async Task<Result<TrashOperationDto>> ExecuteAsync(
        RequestRestoreCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = new RequestRestoreCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<TrashOperationDto>();
        }

        if (TreeLock is null || SpaceReader is null || FolderReader is null || FileReader is null
            || AncestryReader is null || HeightReader is null || NameConflictReader is null
            || OperationReader is null || OperationWriter is null || FolderWriter is null || FileWriter is null
            || EventWriter is null || UnitOfWork is null || TransactionExecutor is null || Clock is null)
        {
            return Result.Fail<TrashOperationDto>(CommonError.DependencyUnavailable());
        }

        return await TransactionExecutor.ExecuteAsync(
            ct => ExecuteInTransactionAsync(command, ct),
            cancellationToken: cancellationToken);
    }

    private async Task<Result<TrashOperationDto>> ExecuteInTransactionAsync(
        RequestRestoreCommand command,
        CancellationToken cancellationToken)
    {
        var mount = command.Mount;
        var scopeResult = await ContentUseCaseSupport.ConfirmActiveScopeAsync(
            TreeLock!,
            SpaceReader!,
            mount,
            TrashRequestSupport.LockMode(command.Target.Type),
            cancellationToken);
        if (scopeResult.IsFailed)
        {
            return Result.Fail<TrashOperationDto>(scopeResult.Errors);
        }

        var rootResult = await TrashRequestSupport.ReadRootAsync(
            command.Target, mount.MountId, FolderReader!, FileReader!, cancellationToken);
        if (rootResult.IsFailed)
        {
            return Result.Fail<TrashOperationDto>(rootResult.Errors);
        }

        if (rootResult.Value is not { } root)
        {
            return Result.Fail<TrashOperationDto>(CommonError.ResourceNotFound());
        }

        var existingResult = await OperationReader!.FindUnfinishedAsync(
            mount.MountId, root.EntryId, TrashOperationType.Restore, cancellationToken);
        if (existingResult.IsFailed)
        {
            return Result.Fail<TrashOperationDto>(existingResult.Errors);
        }

        if (existingResult.Value is { } existing)
        {
            return Result.Ok(TrashUseCaseSupport.ToDto(existing));
        }

        switch (root.Status)
        {
            case ContentLifecycleStatus.Purging or ContentLifecycleStatus.Purged:
                return Result.Fail<TrashOperationDto>(CommonError.ResourceNotFound());
            case ContentLifecycleStatus.Trashing or ContentLifecycleStatus.Restoring:
                return Result.Fail<TrashOperationDto>(TrashUseCaseSupport.OperationConflict());
            case ContentLifecycleStatus.Active:
                return Result.Fail<TrashOperationDto>(TrashUseCaseSupport.InvalidState());
        }

        var ancestorsResult = await TrashRequestSupport.ReadAncestorsAsync(
            root, mount.MountId, AncestryReader!, cancellationToken);
        if (ancestorsResult.IsFailed)
        {
            return Result.Fail<TrashOperationDto>(ancestorsResult.Errors);
        }

        var ancestors = ancestorsResult.Value;
        var ancestorsCheck = TrashRequestSupport.ConfirmAncestors(ancestors, requireActive: false);
        if (ancestorsCheck.IsFailed)
        {
            return Result.Fail<TrashOperationDto>(ancestorsCheck.Errors);
        }

        var destinationResult = await ResolveDestinationAsync(command, root, ancestors, cancellationToken);
        if (destinationResult.IsFailed)
        {
            return Result.Fail<TrashOperationDto>(destinationResult.Errors);
        }

        var destinationParentId = destinationResult.Value;
        var name = command.Name?.Value?.Trim() ?? root.Name;
        var conflictResult = await NameConflictReader!.ExistsAsync(
            mount.MountId,
            destinationParentId,
            name.ToUpperInvariant(),
            root.EntryId,
            cancellationToken);
        if (conflictResult.IsFailed)
        {
            return Result.Fail<TrashOperationDto>(conflictResult.Errors);
        }

        if (conflictResult.Value)
        {
            return Result.Fail<TrashOperationDto>(TrashUseCaseSupport.RestoreNameConflict());
        }

        var now = Clock!.UtcNow;
        var operationResult = await TrashRequestSupport.AddOperationAsync(
            TrashOperationType.Restore,
            mount.Space.SpaceId,
            mount.MountId,
            mount.Space.UserId,
            root,
            now,
            OperationWriter!,
            cancellationToken,
            new(mount.Space.SpacePublicId, mount.MountPublicId));
        if (operationResult.IsFailed)
        {
            return Result.Fail<TrashOperationDto>(operationResult.Errors);
        }

        var operation = operationResult.Value;
        var observedVersion = root.Version;
        var transitionResult = root.BeginRestore(destinationParentId, name, now);
        if (transitionResult.IsFailed)
        {
            return Result.Fail<TrashOperationDto>(transitionResult.Errors);
        }

        var writeResult = await root.WriteAsync(FolderWriter!, FileWriter!, observedVersion, cancellationToken);
        if (writeResult.IsFailed)
        {
            return TrashUseCaseSupport.TranslateRootWriteFailure<TrashOperationDto>(writeResult.Errors, isRestore: true);
        }

        var commitResult = await TrashRequestSupport.CommitRequestAsync(
            operation, EventWriter!, null, UnitOfWork!, isRestore: true, cancellationToken);
        if (commitResult.IsFailed)
        {
            return Result.Fail<TrashOperationDto>(commitResult.Errors);
        }

        return Result.Ok(TrashUseCaseSupport.ToDto(operation));
    }

    /// <summary>
    /// 생략된 목적지는 현재 부모(조상이 모두 ACTIVE여야 한다), 명시적 null은 Mount 최상위, PublicId는 같은 Mount의 활성 폴더다.
    /// 폴더 루트를 다른 폴더 아래로 옮길 때만 깊이를 확인한다.
    /// </summary>
    private async Task<Result<long?>> ResolveDestinationAsync(
        RequestRestoreCommand command,
        TrashRootEntry root,
        IReadOnlyList<FolderAncestor> ancestors,
        CancellationToken cancellationToken)
    {
        if (command.ParentFolderPublicId is not { } parentChange)
        {
            return ancestors.Any(ancestor => ancestor.Status != ContentLifecycleStatus.Active)
                ? Result.Fail<long?>(FolderUseCaseSupport.InvalidStatus())
                : Result.Ok(root.ParentFolderId);
        }

        if (parentChange.Value is not { } destinationPublicId)
        {
            return Result.Ok<long?>(null);
        }

        var mount = command.Mount;
        var destinationReadResult = await FolderReader!.ReadAsync(mount.MountId, destinationPublicId, cancellationToken);
        if (destinationReadResult.IsFailed)
        {
            return Result.Fail<long?>(destinationReadResult.Errors);
        }

        var destinationVisibleResult = FolderUseCaseSupport.RequireVisible(
            destinationReadResult.Value, mount, destinationPublicId);
        if (destinationVisibleResult.IsFailed)
        {
            return Result.Fail<long?>(destinationVisibleResult.Errors);
        }

        var destination = destinationVisibleResult.Value.Folder;
        var destinationAncestryResult = await ContentUseCaseSupport.ReadAncestryAsync(
            AncestryReader!, mount, destination.Id, cancellationToken);
        if (destinationAncestryResult.IsFailed)
        {
            return Result.Fail<long?>(destinationAncestryResult.Errors);
        }

        var destinationAncestry = destinationAncestryResult.Value;
        if (destinationAncestry.Any(ancestor => ancestor.Id == root.EntryId))
        {
            return Result.Fail<long?>(FolderUseCaseSupport.Cycle());
        }

        if (destinationAncestry.Any(ancestor => ancestor.Status != ContentLifecycleStatus.Active))
        {
            return Result.Fail<long?>(FolderUseCaseSupport.InvalidStatus());
        }

        if (root.Type == ContentEntryType.Folder && destination.Id != root.ParentFolderId)
        {
            var depthResult = await ConfirmDepthAsync(
                mount.MountId, root.EntryId, destinationAncestry.Count, cancellationToken);
            if (depthResult.IsFailed)
            {
                return Result.Fail<long?>(depthResult.Errors);
            }
        }

        return Result.Ok<long?>(destination.Id);
    }

    private async Task<Result> ConfirmDepthAsync(
        long mountId,
        long rootId,
        int destinationDepth,
        CancellationToken cancellationToken)
    {
        var allowedHeight = FolderDepthPolicy.AllowedHeightUnder(destinationDepth);
        if (allowedHeight < 1)
        {
            return Result.Fail(FolderUseCaseSupport.DepthExceeded());
        }

        var heightResult = await HeightReader!.ExceedsAsync(mountId, rootId, allowedHeight, cancellationToken);
        if (heightResult.IsFailed)
        {
            return Result.Fail(heightResult.Errors);
        }

        return heightResult.Value ? Result.Fail(FolderUseCaseSupport.DepthExceeded()) : Result.Ok();
    }
}
