using CloudSharp.Core.Abstractions.Persistence;
using CloudSharp.Core.Abstractions.Transactions;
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

    internal UpdateFolderUseCase(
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

    public Task<Result<FolderResultDto>> ExecuteAsync(
        UpdateFolderCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = new UpdateFolderCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<FolderResultDto>());
        }

        return Task.FromException<Result<FolderResultDto>>(new NotImplementedException());
    }
}
