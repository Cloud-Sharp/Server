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
using CloudSharp.Core.UseCases.Trash.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Trash.PurgeRequests;

public sealed class RequestPurgeUseCase : IUseCase<RequestPurgeCommand, TrashOperationDto>
{
    private IContentTreeLock TreeLock { get; } = null!;
    private ISpaceAuthorizationReader SpaceReader { get; } = null!;
    private IFolderReader FolderReader { get; } = null!;
    private IFileReader FileReader { get; } = null!;
    private IFolderAncestryReader AncestryReader { get; } = null!;
    private ITrashOperationReader OperationReader { get; } = null!;
    private ITrashOperationWriter OperationWriter { get; } = null!;
    private IFolderWriter FolderWriter { get; } = null!;
    private IFileWriter FileWriter { get; } = null!;
    private ITrashOperationEventWriter EventWriter { get; } = null!;
    private ITrashOperationAuditWriter AuditWriter { get; } = null!;
    private IUnitOfWork UnitOfWork { get; } = null!;
    private ITransactionExecutor TransactionExecutor { get; } = null!;
    private IClock Clock { get; } = null!;

    public RequestPurgeUseCase() { }

    internal RequestPurgeUseCase(
        IContentTreeLock treeLock,
        ISpaceAuthorizationReader spaceReader,
        IFolderReader folderReader,
        IFileReader fileReader,
        IFolderAncestryReader ancestryReader,
        ITrashOperationReader operationReader,
        ITrashOperationWriter operationWriter,
        IFolderWriter folderWriter,
        IFileWriter fileWriter,
        ITrashOperationEventWriter eventWriter,
        ITrashOperationAuditWriter auditWriter,
        IUnitOfWork unitOfWork,
        ITransactionExecutor transactionExecutor,
        IClock clock)
    {
        TreeLock = treeLock;
        SpaceReader = spaceReader;
        FolderReader = folderReader;
        FileReader = fileReader;
        AncestryReader = ancestryReader;
        OperationReader = operationReader;
        OperationWriter = operationWriter;
        FolderWriter = folderWriter;
        FileWriter = fileWriter;
        EventWriter = eventWriter;
        AuditWriter = auditWriter;
        UnitOfWork = unitOfWork;
        TransactionExecutor = transactionExecutor;
        Clock = clock;
    }

    public async Task<Result<TrashOperationDto>> ExecuteAsync(
        RequestPurgeCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = new RequestPurgeCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<TrashOperationDto>();
        }

        if (TreeLock is null || SpaceReader is null || FolderReader is null || FileReader is null
            || AncestryReader is null || OperationReader is null || OperationWriter is null
            || FolderWriter is null || FileWriter is null || EventWriter is null || AuditWriter is null
            || UnitOfWork is null || TransactionExecutor is null || Clock is null)
        {
            return Result.Fail<TrashOperationDto>(CommonError.DependencyUnavailable());
        }

        return await TransactionExecutor.ExecuteAsync(
            ct => ExecuteInTransactionAsync(command, ct),
            cancellationToken: cancellationToken);
    }

    private async Task<Result<TrashOperationDto>> ExecuteInTransactionAsync(
        RequestPurgeCommand command,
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
            mount.MountId, root.EntryId, TrashOperationType.Purge, cancellationToken);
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

        var ancestorsCheck = TrashRequestSupport.ConfirmAncestors(ancestorsResult.Value, requireActive: false);
        if (ancestorsCheck.IsFailed)
        {
            return Result.Fail<TrashOperationDto>(ancestorsCheck.Errors);
        }

        var now = Clock!.UtcNow;
        var operationResult = await TrashRequestSupport.AddOperationAsync(
            TrashOperationType.Purge,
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
        var transitionResult = root.BeginPurge(operation.Id, now);
        if (transitionResult.IsFailed)
        {
            return Result.Fail<TrashOperationDto>(transitionResult.Errors);
        }

        var writeResult = await root.WriteAsync(FolderWriter!, FileWriter!, observedVersion, cancellationToken);
        if (writeResult.IsFailed)
        {
            return TrashUseCaseSupport.TranslateRootWriteFailure<TrashOperationDto>(writeResult.Errors, isRestore: false);
        }

        var commitResult = await TrashRequestSupport.CommitRequestAsync(
            operation, EventWriter!, AuditWriter!, UnitOfWork!, isRestore: false, cancellationToken);
        if (commitResult.IsFailed)
        {
            return Result.Fail<TrashOperationDto>(commitResult.Errors);
        }

        return Result.Ok(TrashUseCaseSupport.ToDto(operation));
    }
}
