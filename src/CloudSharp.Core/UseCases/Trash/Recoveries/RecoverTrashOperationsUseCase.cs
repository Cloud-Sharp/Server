using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence.Trash;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.Domain.TrashOperations;
using CloudSharp.Core.Domain.TrashOperations.Event;
using CloudSharp.Core.UseCases.Trash.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Trash.Recoveries;

public sealed class RecoverTrashOperationsUseCase
    : IUseCase<RecoverTrashOperationsCommand, RecoverTrashOperationsResultDto>
{
    private ITrashMaintenanceReader MaintenanceReader { get; } = null!;
    private ITrashOperationWriter OperationWriter { get; } = null!;
    private ITrashOperationEventWriter EventWriter { get; } = null!;
    private IEventCollector Collector { get; } = null!;
    private IUnitOfWork UnitOfWork { get; } = null!;
    private ITransactionExecutor TransactionExecutor { get; } = null!;
    private IClock Clock { get; } = null!;

    public RecoverTrashOperationsUseCase() { }

    internal RecoverTrashOperationsUseCase(
        ITrashMaintenanceReader maintenanceReader,
        ITrashOperationWriter operationWriter,
        ITrashOperationEventWriter eventWriter,
        IEventCollector collector,
        IUnitOfWork unitOfWork,
        ITransactionExecutor transactionExecutor,
        IClock clock)
    {
        MaintenanceReader = maintenanceReader;
        OperationWriter = operationWriter;
        EventWriter = eventWriter;
        Collector = collector;
        UnitOfWork = unitOfWork;
        TransactionExecutor = transactionExecutor;
        Clock = clock;
    }

    public async Task<Result<RecoverTrashOperationsResultDto>> ExecuteAsync(
        RecoverTrashOperationsCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = new RecoverTrashOperationsCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<RecoverTrashOperationsResultDto>();
        }

        if (MaintenanceReader is null || OperationWriter is null || EventWriter is null || Collector is null || UnitOfWork is null
            || TransactionExecutor is null || Clock is null)
        {
            return Result.Fail<RecoverTrashOperationsResultDto>(CommonError.DependencyUnavailable());
        }

        var now = Clock.UtcNow;
        var dueResult = await MaintenanceReader.ReadDueAsync(now, cancellationToken);
        if (dueResult.IsFailed)
        {
            return Result.Fail<RecoverTrashOperationsResultDto>(dueResult.Errors);
        }

        foreach (var operation in dueResult.Value)
        {
            var recoveryResult = await TransactionExecutor.ExecuteAsync(
                ct => RecoverAsync(operation, now, ct),
                cancellationToken: cancellationToken);
            if (recoveryResult.IsFailed)
            {
                return Result.Fail<RecoverTrashOperationsResultDto>(recoveryResult.Errors);
            }
        }

        return Result.Ok(new RecoverTrashOperationsResultDto());
    }

    /// <summary>
    /// 재시도 대기가 끝난 FAILED 작업은 Retry로 PENDING으로 되돌리고, lease가 끝났거나 전달이 지연된 작업은 상태를
    /// 바꾸지 않고 Job만 다시 보낸다. 소진된 작업은 관리자 재시작까지 그대로 둔다.
    /// </summary>
    private async Task<Result> RecoverAsync(
        TrashOperationSnapshot operation,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        switch (operation.Status)
        {
            case TrashOperationStatus.Failed when operation.LastErrorCode == ErrorCodes.Trash.RetryExhausted:
            case TrashOperationStatus.Processing when operation.LeaseExpiresAt > now:
            case TrashOperationStatus.Completed:
                return Result.Ok();
            case TrashOperationStatus.Failed:
                return await RetryAsync(operation, now, cancellationToken);
            default:
                Collector.Add(new TrashOperationRequested(operation.PublicId, now));
                return await SaveAsync(cancellationToken);
        }
    }

    /// <summary>관찰한 상태가 여전히 FAILED일 때만 PENDING으로 되돌린다. 다른 처리자가 먼저 바꿨으면 아무것도 등록하지 않는다.</summary>
    private async Task<Result> RetryAsync(
        TrashOperationSnapshot operation,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var domain = operation.ToDomain();
        var retryResult = domain.Retry(now);
        if (retryResult.IsFailed)
        {
            return retryResult;
        }

        var change = TrashOperationSnapshot.FromDomain(domain);
        var accepted = await OperationWriter!.TryUpdateAsync(change, operation, cancellationToken);
        if (accepted.IsFailed)
        {
            return Result.Fail(accepted.Errors);
        }

        if (!accepted.Value) return Result.Ok();

        var eventResult = await EventWriter!.AddAsync(
            TrashOperationEventKind.TrashOperationRequested, change.PublicId, cancellationToken);
        if (eventResult.IsFailed)
        {
            return eventResult;
        }
        return await SaveAsync(cancellationToken);
    }

    private async Task<Result> SaveAsync(CancellationToken cancellationToken)
    {
        var saveResult = await UnitOfWork!.SaveChangesAsync(cancellationToken);
        return saveResult.IsSuccess ? Result.Ok() : Result.Fail(saveResult.Errors);
    }
}
