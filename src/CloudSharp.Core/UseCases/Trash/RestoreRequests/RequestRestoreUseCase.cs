using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Common.Time;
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

    public Task<Result<TrashOperationDto>> ExecuteAsync(
        RequestRestoreCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = new RequestRestoreCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<TrashOperationDto>());
        }

        throw new NotImplementedException();
    }
}
