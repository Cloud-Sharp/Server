using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.UseCases.Trash.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Trash.AdminRetries;

public sealed class RetryTrashOperationUseCase : IUseCase<RetryTrashOperationCommand, TrashOperationDto>
{
    private ITrashOperationReader OperationReader { get; } = null!;
    private ITrashOperationWriter OperationWriter { get; } = null!;
    private ITrashOperationEventWriter EventWriter { get; } = null!;
    private ITrashOperationAuditWriter AuditWriter { get; } = null!;
    private IUnitOfWork UnitOfWork { get; } = null!;
    private ITransactionExecutor TransactionExecutor { get; } = null!;
    private IClock Clock { get; } = null!;

    public RetryTrashOperationUseCase() { }

    internal RetryTrashOperationUseCase(
        ITrashOperationReader operationReader,
        ITrashOperationWriter operationWriter,
        ITrashOperationEventWriter eventWriter,
        ITrashOperationAuditWriter auditWriter,
        IUnitOfWork unitOfWork,
        ITransactionExecutor transactionExecutor,
        IClock clock)
    {
        OperationReader = operationReader;
        OperationWriter = operationWriter;
        EventWriter = eventWriter;
        AuditWriter = auditWriter;
        UnitOfWork = unitOfWork;
        TransactionExecutor = transactionExecutor;
        Clock = clock;
    }

    public Task<Result<TrashOperationDto>> ExecuteAsync(
        RetryTrashOperationCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = new RetryTrashOperationCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<TrashOperationDto>());
        }

        throw new NotImplementedException();
    }
}
