using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence;
using CloudSharp.Core.Abstractions.Storage;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.UseCases.Trash.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Trash.Processing;

/// <summary>
/// Worker가 전달받은 작업을 처리한다. 시도 수가 최대 시도 수에 이른 처리가 실패하면 작업을
/// <c>TRASH_RETRY_EXHAUSTED</c>로 기록하고, 결과에 원래 원인을 담는다.
/// </summary>
public sealed class ProcessTrashOperationUseCase
    : IUseCase<ProcessTrashOperationCommand, ProcessTrashOperationResultDto>
{
    private ITrashOperationReader OperationReader { get; } = null!;
    private ITrashOperationWriter OperationWriter { get; } = null!;
    private ITrashTreeReader TreeReader { get; } = null!;
    private IFolderReader FolderReader { get; } = null!;
    private IFileReader FileReader { get; } = null!;
    private IFolderWriter FolderWriter { get; } = null!;
    private IFileWriter FileWriter { get; } = null!;
    private ITrashFileStorageDeleter StorageDeleter { get; } = null!;
    private ISpaceRepository SpaceRepository { get; } = null!;
    private ITrashOperationEventWriter EventWriter { get; } = null!;
    private IUnitOfWork UnitOfWork { get; } = null!;
    private ITransactionExecutor TransactionExecutor { get; } = null!;
    private IClock Clock { get; } = null!;
    private TimeSpan LeaseDuration { get; }
    private int MaxAttempts { get; }

    public ProcessTrashOperationUseCase() { }

    internal ProcessTrashOperationUseCase(
        ITrashOperationReader operationReader,
        ITrashOperationWriter operationWriter,
        ITrashTreeReader treeReader,
        IFolderReader folderReader,
        IFileReader fileReader,
        IFolderWriter folderWriter,
        IFileWriter fileWriter,
        ITrashFileStorageDeleter storageDeleter,
        ISpaceRepository spaceRepository,
        ITrashOperationEventWriter eventWriter,
        IUnitOfWork unitOfWork,
        ITransactionExecutor transactionExecutor,
        IClock clock,
        TimeSpan leaseDuration,
        int maxAttempts)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxAttempts, 1);

        OperationReader = operationReader;
        OperationWriter = operationWriter;
        TreeReader = treeReader;
        FolderReader = folderReader;
        FileReader = fileReader;
        FolderWriter = folderWriter;
        FileWriter = fileWriter;
        StorageDeleter = storageDeleter;
        SpaceRepository = spaceRepository;
        EventWriter = eventWriter;
        UnitOfWork = unitOfWork;
        TransactionExecutor = transactionExecutor;
        Clock = clock;
        LeaseDuration = leaseDuration;
        MaxAttempts = maxAttempts;
    }

    public Task<Result<ProcessTrashOperationResultDto>> ExecuteAsync(
        ProcessTrashOperationCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = new ProcessTrashOperationCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<ProcessTrashOperationResultDto>());
        }

        throw new NotImplementedException();
    }
}
