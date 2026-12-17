using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Abstractions.Persistence.Spaces;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.UseCases.Files.Dtos;
using CloudSharp.Core.UseCases.Folders;
using FluentResults;

namespace CloudSharp.Core.UseCases.Files.MetadataUpdates;

public sealed class UpdateFileUseCase : IUseCase<UpdateFileCommand, FileResultDto>
{
    private IContentTreeLock? TreeLock { get; }
    private ISpaceAuthorizationReader? SpaceReader { get; }
    private IFileReader? FileReader { get; }
    private IFolderReader? FolderReader { get; }
    private IFolderAncestryReader? AncestryReader { get; }
    private IContentNameConflictReader? NameConflictReader { get; }
    private IFileWriter? FileWriter { get; }
    private IFileAnnotationReader? AnnotationReader { get; }
    private IMalwareScanPolicyReader? ScanPolicyReader { get; }
    private IUnitOfWork? UnitOfWork { get; }
    private ITransactionExecutor? TransactionExecutor { get; }
    private IClock? Clock { get; }

    public UpdateFileUseCase() { }

    public UpdateFileUseCase(
        IContentTreeLock treeLock,
        ISpaceAuthorizationReader spaceReader,
        IFileReader fileReader,
        IFolderReader folderReader,
        IFolderAncestryReader ancestryReader,
        IContentNameConflictReader nameConflictReader,
        IFileWriter fileWriter,
        IFileAnnotationReader annotationReader,
        IMalwareScanPolicyReader scanPolicyReader,
        IUnitOfWork unitOfWork,
        ITransactionExecutor transactionExecutor,
        IClock clock)
    {
        ArgumentNullException.ThrowIfNull(treeLock);
        ArgumentNullException.ThrowIfNull(spaceReader);
        ArgumentNullException.ThrowIfNull(fileReader);
        ArgumentNullException.ThrowIfNull(folderReader);
        ArgumentNullException.ThrowIfNull(ancestryReader);
        ArgumentNullException.ThrowIfNull(nameConflictReader);
        ArgumentNullException.ThrowIfNull(fileWriter);
        ArgumentNullException.ThrowIfNull(annotationReader);
        ArgumentNullException.ThrowIfNull(scanPolicyReader);
        ArgumentNullException.ThrowIfNull(unitOfWork);
        ArgumentNullException.ThrowIfNull(transactionExecutor);
        ArgumentNullException.ThrowIfNull(clock);
        TreeLock = treeLock;
        SpaceReader = spaceReader;
        FileReader = fileReader;
        FolderReader = folderReader;
        AncestryReader = ancestryReader;
        NameConflictReader = nameConflictReader;
        FileWriter = fileWriter;
        AnnotationReader = annotationReader;
        ScanPolicyReader = scanPolicyReader;
        UnitOfWork = unitOfWork;
        TransactionExecutor = transactionExecutor;
        Clock = clock;
    }

    public async Task<Result<FileResultDto>> ExecuteAsync(
        UpdateFileCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = new UpdateFileCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<FileResultDto>();
        }

        if (TreeLock is null || SpaceReader is null || FileReader is null || FolderReader is null
            || AncestryReader is null || NameConflictReader is null || FileWriter is null
            || AnnotationReader is null || ScanPolicyReader is null || UnitOfWork is null
            || TransactionExecutor is null || Clock is null)
        {
            return Result.Fail<FileResultDto>(CommonError.DependencyUnavailable());
        }

        return await TransactionExecutor.ExecuteAsync(
            ct => ExecuteInTransactionAsync(command, ct),
            cancellationToken: cancellationToken);
    }

    private async Task<Result<FileResultDto>> ExecuteInTransactionAsync(
        UpdateFileCommand command,
        CancellationToken cancellationToken)
    {
        var scopeResult = await ContentUseCaseSupport.ConfirmActiveScopeAsync(
            TreeLock!,
            SpaceReader!,
            command.Mount,
            ContentTreeLockMode.Shared,
            cancellationToken);
        if (scopeResult.IsFailed)
        {
            return Result.Fail<FileResultDto>(scopeResult.Errors);
        }

        var targetReadResult = await FileReader!.ReadAsync(
            command.Mount.MountId,
            command.FilePublicId,
            cancellationToken);
        if (targetReadResult.IsFailed)
        {
            return Result.Fail<FileResultDto>(targetReadResult.Errors);
        }

        var targetVisibleResult = FileUseCaseSupport.RequireVisible(
            targetReadResult.Value,
            command.Mount,
            command.FilePublicId);
        if (targetVisibleResult.IsFailed)
        {
            return Result.Fail<FileResultDto>(targetVisibleResult.Errors);
        }

        var targetSnapshot = targetVisibleResult.Value;
        var target = targetSnapshot.File;
        if (target.Version != command.ExpectedVersion)
        {
            return Result.Fail<FileResultDto>(CommonError.PreconditionFailed());
        }

        if (target.LifecycleStatus != ContentLifecycleStatus.Active)
        {
            return Result.Fail<FileResultDto>(FileUseCaseSupport.InvalidStatus());
        }

        IReadOnlyList<FolderAncestor> finalParentChain = [];
        if (target.ParentFolderId is { } currentParentId)
        {
            var sourceAncestryResult = await ContentUseCaseSupport.ReadAncestryAsync(
                AncestryReader!,
                command.Mount,
                currentParentId,
                cancellationToken);
            if (sourceAncestryResult.IsFailed)
            {
                return Result.Fail<FileResultDto>(sourceAncestryResult.Errors);
            }

            if (sourceAncestryResult.Value.Any(
                    ancestor => ancestor.Status != ContentLifecycleStatus.Active))
            {
                return Result.Fail<FileResultDto>(FileUseCaseSupport.InvalidStatus());
            }

            finalParentChain = sourceAncestryResult.Value;
        }

        var finalParentId = target.ParentFolderId;
        var finalParentPublicId = targetSnapshot.ParentFolderPublicId;
        if (command.ParentFolderPublicId is { } parentChange)
        {
            if (parentChange.Value is { } destinationPublicId)
            {
                var destinationReadResult = await FolderReader!.ReadAsync(
                    command.Mount.MountId,
                    destinationPublicId,
                    cancellationToken);
                if (destinationReadResult.IsFailed)
                {
                    return Result.Fail<FileResultDto>(destinationReadResult.Errors);
                }

                var destinationVisibleResult = FolderUseCaseSupport.RequireVisible(
                    destinationReadResult.Value,
                    command.Mount,
                    destinationPublicId);
                if (destinationVisibleResult.IsFailed)
                {
                    return Result.Fail<FileResultDto>(destinationVisibleResult.Errors);
                }

                var destination = destinationVisibleResult.Value.Folder;
                var destinationAncestryResult = await ContentUseCaseSupport.ReadAncestryAsync(
                    AncestryReader!,
                    command.Mount,
                    destination.Id,
                    cancellationToken);
                if (destinationAncestryResult.IsFailed)
                {
                    return Result.Fail<FileResultDto>(destinationAncestryResult.Errors);
                }

                if (destinationAncestryResult.Value.Any(
                        ancestor => ancestor.Status != ContentLifecycleStatus.Active))
                {
                    return Result.Fail<FileResultDto>(FolderUseCaseSupport.InvalidStatus());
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
        if (finalName != target.Name || finalParentId != target.ParentFolderId)
        {
            var conflictResult = await NameConflictReader!.ExistsAsync(
                command.Mount.MountId,
                finalParentId,
                finalName.ToUpperInvariant(),
                target.Id,
                cancellationToken);
            if (conflictResult.IsFailed)
            {
                return Result.Fail<FileResultDto>(conflictResult.Errors);
            }

            if (conflictResult.Value)
            {
                return Result.Fail<FileResultDto>(FileUseCaseSupport.NameConflict());
            }

            var observedVersion = target.Version;
            var mutationResult = target.UpdateNameAndParent(command.Name?.Value, finalParentId, Clock!.UtcNow,
            new(command.Mount.Space.SpacePublicId, command.Mount.MountPublicId));
            if (mutationResult.IsFailed)
            {
                return FileUseCaseSupport.TranslateDomainFailure<FileResultDto>(mutationResult.Errors);
            }

            var updateResult = await FileWriter!.UpdateAsync(target, observedVersion, cancellationToken);
            if (updateResult.IsFailed)
            {
                return FileUseCaseSupport.TranslatePersistenceFailure<FileResultDto>(updateResult.Errors);
            }

            var saveResult = await UnitOfWork!.SaveChangesAsync(cancellationToken);
            if (saveResult.IsFailed)
            {
                return FileUseCaseSupport.TranslatePersistenceFailure<FileResultDto>(saveResult.Errors);
            }
        }

        return await FileUseCaseSupport.ReadResultAsync(
            command.Mount,
            targetSnapshot,
            finalParentPublicId,
            ContentUseCaseSupport.ToAncestors(finalParentChain),
            AnnotationReader!,
            ScanPolicyReader!,
            cancellationToken);
    }
}
