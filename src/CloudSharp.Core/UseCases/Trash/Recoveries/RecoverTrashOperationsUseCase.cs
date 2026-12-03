using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.UseCases.Trash.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Trash.Recoveries;

public sealed class RecoverTrashOperationsUseCase
    : IUseCase<RecoverTrashOperationsCommand, RecoverTrashOperationsResultDto>
{
    private ITrashMaintenanceReader MaintenanceReader { get; } = null!;
    private ITrashOperationWriter OperationWriter { get; } = null!;
    private ITrashOperationEventWriter EventWriter { get; } = null!;
    private IUnitOfWork UnitOfWork { get; } = null!;
    private ITransactionExecutor TransactionExecutor { get; } = null!;
    private IClock Clock { get; } = null!;

    public RecoverTrashOperationsUseCase() { }

    internal RecoverTrashOperationsUseCase(
        ITrashMaintenanceReader maintenanceReader,
        ITrashOperationWriter operationWriter,
        ITrashOperationEventWriter eventWriter,
        IUnitOfWork unitOfWork,
        ITransactionExecutor transactionExecutor,
        IClock clock)
    {
        MaintenanceReader = maintenanceReader;
        OperationWriter = operationWriter;
        EventWriter = eventWriter;
        UnitOfWork = unitOfWork;
        TransactionExecutor = transactionExecutor;
        Clock = clock;
    }

    public Task<Result<RecoverTrashOperationsResultDto>> ExecuteAsync(
        RecoverTrashOperationsCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = new RecoverTrashOperationsCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<RecoverTrashOperationsResultDto>());
        }

        throw new NotImplementedException();
    }
}
