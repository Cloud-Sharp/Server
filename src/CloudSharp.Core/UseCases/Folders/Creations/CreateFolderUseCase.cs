using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Abstractions.Persistence.Spaces;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.Domain.Folders;
using CloudSharp.Core.UseCases.Folders.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Folders.Creations;

public sealed class CreateFolderUseCase : IUseCase<CreateFolderCommand, FolderResultDto>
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

    public CreateFolderUseCase() { }

    public CreateFolderUseCase(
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
        CreateFolderCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = new CreateFolderCommandValidator().Validate(command);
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
        CreateFolderCommand command,
        CancellationToken cancellationToken)
    {
        var scopeResult = await FolderUseCaseSupport.ConfirmActiveScopeAsync(
            TreeLock!,
            SpaceReader!,
            command.Mount,
            ContentTreeLockMode.Shared,
            cancellationToken);
        if (scopeResult.IsFailed)
        {
            return Result.Fail<FolderResultDto>(scopeResult.Errors);
        }

        FolderReadSnapshot? parent = null;
        IReadOnlyList<FolderAncestor> parentChain = [];
        if (command.ParentFolderPublicId is { } parentPublicId)
        {
            var readResult = await FolderReader!.ReadAsync(
                command.Mount.MountId,
                parentPublicId,
                cancellationToken);
            if (readResult.IsFailed)
            {
                return Result.Fail<FolderResultDto>(readResult.Errors);
            }

            var visibleResult = FolderUseCaseSupport.RequireVisible(
                readResult.Value,
                command.Mount,
                parentPublicId);
            if (visibleResult.IsFailed)
            {
                return Result.Fail<FolderResultDto>(visibleResult.Errors);
            }

            parent = visibleResult.Value;
            var ancestryResult = await FolderUseCaseSupport.ReadActiveAncestryAsync(
                AncestryReader!,
                command.Mount,
                parent.Folder.Id,
                cancellationToken);
            if (ancestryResult.IsFailed)
            {
                return Result.Fail<FolderResultDto>(ancestryResult.Errors);
            }

            if (!FolderDepthPolicy.CanCreateUnder(ancestryResult.Value.Count))
            {
                return Result.Fail<FolderResultDto>(FolderUseCaseSupport.DepthExceeded());
            }

            parentChain = ancestryResult.Value;
        }

        var normalizedName = command.Name.Trim().ToUpperInvariant();
        var conflictResult = await NameConflictReader!.ExistsAsync(
            command.Mount.MountId,
            parent?.Folder.Id,
            normalizedName,
            excludedEntryId: null,
            cancellationToken);
        if (conflictResult.IsFailed)
        {
            return Result.Fail<FolderResultDto>(conflictResult.Errors);
        }

        if (conflictResult.Value)
        {
            return Result.Fail<FolderResultDto>(FolderUseCaseSupport.NameConflict());
        }

        var createResult = Folder.Create(
            command.Mount.Space.SpaceId,
            command.Mount.MountId,
            parent?.Folder.Id,
            command.Mount.Space.UserId,
            command.Name,
            Clock!.UtcNow,
            new(command.Mount.Space.SpacePublicId, command.Mount.MountPublicId));
        if (createResult.IsFailed)
        {
            return FolderUseCaseSupport.TranslateDomainFailure<FolderResultDto>(createResult.Errors);
        }

        var folder = createResult.Value;
        var addResult = await FolderWriter!.AddAsync(folder, cancellationToken);
        if (addResult.IsFailed)
        {
            return FolderUseCaseSupport.TranslatePersistenceFailure<FolderResultDto>(addResult.Errors);
        }

        var saveResult = await UnitOfWork!.SaveChangesAsync(cancellationToken);
        if (saveResult.IsFailed)
        {
            return FolderUseCaseSupport.TranslatePersistenceFailure<FolderResultDto>(saveResult.Errors);
        }

        return Result.Ok(FolderUseCaseSupport.ToResult(
            command.Mount,
            new FolderReadSnapshot(folder, parent?.Folder.PublicId),
            parent?.Folder.PublicId,
            ContentUseCaseSupport.ToAncestors(parentChain)));
    }
}
