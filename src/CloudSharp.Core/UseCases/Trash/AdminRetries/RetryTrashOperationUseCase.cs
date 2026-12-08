using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence.Trash;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.Domain.TrashOperations;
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

    public async Task<Result<TrashOperationDto>> ExecuteAsync(
        RetryTrashOperationCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = new RetryTrashOperationCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<TrashOperationDto>();
        }

        if (OperationReader is null || OperationWriter is null || EventWriter is null || AuditWriter is null
            || UnitOfWork is null || TransactionExecutor is null || Clock is null)
        {
            return Result.Fail<TrashOperationDto>(CommonError.DependencyUnavailable());
        }

        return await TransactionExecutor.ExecuteAsync(
            ct => ExecuteInTransactionAsync(command, ct),
            cancellationToken: cancellationToken);
    }

    /// <summary>
    /// 작업에는 ETag가 없으므로 상태로 경합을 막는다. 관리자 재시작은 시도 수를 0으로 되돌리고 저장된 진행 위치부터
    /// 다시 처리하게 하며, 같은 트랜잭션에 전달 이벤트와 사유 감사를 남긴다.
    /// </summary>
    private async Task<Result<TrashOperationDto>> ExecuteInTransactionAsync(
        RetryTrashOperationCommand command,
        CancellationToken cancellationToken)
    {
        var readResult = await OperationReader!.ReadAsync(command.OperationPublicId, cancellationToken);
        if (readResult.IsFailed)
        {
            return Result.Fail<TrashOperationDto>(readResult.Errors);
        }

        var observed = readResult.Value;
        if (observed is null)
        {
            return Result.Fail<TrashOperationDto>(CommonError.ResourceNotFound());
        }

        if (observed.Status != TrashOperationStatus.Failed)
        {
            return Result.Fail<TrashOperationDto>(TrashUseCaseSupport.InvalidState());
        }

        var domain = observed.ToDomain();
        var restartResult = domain.Restart(Clock!.UtcNow);
        if (restartResult.IsFailed)
        {
            return Result.Fail<TrashOperationDto>(restartResult.Errors);
        }

        var change = TrashOperationSnapshot.FromDomain(domain);
        var updateResult = await OperationWriter!.TryUpdateAsync(change, observed, cancellationToken);
        if (updateResult.IsFailed)
        {
            return Result.Fail<TrashOperationDto>(updateResult.Errors);
        }

        if (!updateResult.Value)
        {
            return Result.Fail<TrashOperationDto>(TrashUseCaseSupport.InvalidState());
        }

        var eventResult = await EventWriter!.AddAsync(
            TrashOperationEventKind.TrashOperationRequested, change.PublicId, cancellationToken);
        if (eventResult.IsFailed)
        {
            return Result.Fail<TrashOperationDto>(eventResult.Errors);
        }

        var auditResult = await AuditWriter!.RecordRestartAsync(
            change, command.Admin.Actor.UserId, command.Reason, cancellationToken);
        if (auditResult.IsFailed)
        {
            return Result.Fail<TrashOperationDto>(auditResult.Errors);
        }

        var saveResult = await UnitOfWork!.SaveChangesAsync(cancellationToken);
        if (saveResult.IsFailed)
        {
            return Result.Fail<TrashOperationDto>(saveResult.Errors);
        }

        return Result.Ok(TrashUseCaseSupport.ToDto(change));
    }
}
