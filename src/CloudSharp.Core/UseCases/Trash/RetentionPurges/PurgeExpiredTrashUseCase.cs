using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.UseCases.Trash.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Trash.RetentionPurges;

public sealed class PurgeExpiredTrashUseCase : IUseCase<PurgeExpiredTrashCommand, PurgeExpiredTrashResultDto>
{
    private ITrashRetentionReader RetentionReader { get; } = null!;
    private ISpaceRepository SpaceRepository { get; } = null!;
    private IContentTreeLock TreeLock { get; } = null!;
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
    private TimeSpan RetentionPeriod { get; }

    public PurgeExpiredTrashUseCase() { }

    internal PurgeExpiredTrashUseCase(
        ITrashRetentionReader retentionReader,
        ISpaceRepository spaceRepository,
        IContentTreeLock treeLock,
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
        IClock clock,
        TimeSpan retentionPeriod)
    {
        RetentionReader = retentionReader;
        SpaceRepository = spaceRepository;
        TreeLock = treeLock;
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
        RetentionPeriod = retentionPeriod;
    }

    public Task<Result<PurgeExpiredTrashResultDto>> ExecuteAsync(
        PurgeExpiredTrashCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = new PurgeExpiredTrashCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<PurgeExpiredTrashResultDto>());
        }

        throw new NotImplementedException();
    }
}
