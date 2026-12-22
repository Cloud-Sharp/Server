using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence.Trash;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.Domain.TrashOperations;
using CloudSharp.Core.Domain.TrashOperations.Event;
using CloudSharp.Core.UseCases.Trash.Dtos;
using CloudSharp.Core.UseCases.Workers;
using FluentResults;

namespace CloudSharp.Core.UseCases.Trash.Recoveries;

public sealed class RecoverTrashOperationsUseCase
    : IUseCase<RecoverTrashOperationsCommand, RecoverTrashOperationsResultDto>
{
    private ITrashMaintenanceReader MaintenanceReader { get; }
    private ITrashOperationWriter OperationWriter { get; }
    private IEventCollector Collector { get; }
    private IUnitOfWork UnitOfWork { get; }
    private ITransactionExecutor TransactionExecutor { get; }
    private IClock Clock { get; }

    private JobDeliveryGuard Delivery { get; }
    private TrashRecoverySettings Settings { get; }

    public RecoverTrashOperationsUseCase(
        ITrashMaintenanceReader maintenanceReader,
        ITrashOperationWriter operationWriter,
        IEventCollector collector,
        IUnitOfWork unitOfWork,
        ITransactionExecutor transactionExecutor,
        IClock clock,
        JobDeliveryGuard delivery,
        TrashRecoverySettings settings)
    {
        Delivery = delivery;
        Settings = settings;
        MaintenanceReader = maintenanceReader;
        OperationWriter = operationWriter;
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

        cancellationToken.ThrowIfCancellationRequested();
        var now = Clock.UtcNow;
        var dueResult = await MaintenanceReader.ReadDueAsync(now, cancellationToken);
        if (dueResult.IsFailed)
        {
            return Result.Fail<RecoverTrashOperationsResultDto>(dueResult.Errors);
        }

        foreach (var operation in dueResult.Value)
        {
            var recoveryResult = await TransactionExecutor.ExecuteAsync(
                ct => RecoverAsync(operation.PublicId, now, ct),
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
        Guid operationPublicId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var locked = await MaintenanceReader.ReadForUpdateAsync(operationPublicId, cancellationToken);
        if (locked.IsFailed) return Result.Fail(locked.Errors);
        if (locked.Value is not { } operation || !Settings.IsDue(operation, now)) return Result.Ok();

        var allowed = await Delivery.CanRecoverAsync("TrashOperationRequested", operation.PublicId, cancellationToken);
        if (allowed.IsFailed) return Result.Fail(allowed.Errors);
        if (!allowed.Value) return Result.Ok();

        if (operation.Status == TrashOperationStatus.Failed)
            return await RetryAsync(operation, now, cancellationToken);

        Collector.Add(new TrashOperationRequested(operation.PublicId, now));
        return await SaveAsync(cancellationToken);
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

        var accepted = await OperationWriter.TryUpdateAsync(domain, operation, cancellationToken);
        if (accepted.IsFailed)
        {
            return Result.Fail(accepted.Errors);
        }

        if (!accepted.Value) return Result.Ok();

        return await SaveAsync(cancellationToken);
    }

    private async Task<Result> SaveAsync(CancellationToken cancellationToken)
    {
        var saveResult = await UnitOfWork.SaveChangesAsync(cancellationToken);
        return saveResult.IsSuccess ? Result.Ok() : Result.Fail(saveResult.Errors);
    }
}
