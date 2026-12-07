using CloudSharp.Core.Abstractions.Persistence;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.UseCases.Trash.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Trash.Cleanups;

public sealed class CleanupPurgedContentUseCase : IUseCase<CleanupPurgedContentCommand, CleanupPurgedContentResultDto>
{
    private IPurgedContentCleaner Cleaner { get; } = null!;
    private IShareLinkCleaner ShareLinkCleaner { get; } = null!;
    private IUnitOfWork UnitOfWork { get; } = null!;
    private ITransactionExecutor TransactionExecutor { get; } = null!;
    private IClock Clock { get; } = null!;
    private TimeSpan ContentRetentionPeriod { get; }
    private TimeSpan OperationRetentionPeriod { get; }

    public CleanupPurgedContentUseCase() { }

    internal CleanupPurgedContentUseCase(
        IPurgedContentCleaner cleaner,
        IShareLinkCleaner shareLinkCleaner,
        IUnitOfWork unitOfWork,
        ITransactionExecutor transactionExecutor,
        IClock clock,
        TimeSpan contentRetentionPeriod,
        TimeSpan operationRetentionPeriod)
    {
        Cleaner = cleaner;
        ShareLinkCleaner = shareLinkCleaner;
        UnitOfWork = unitOfWork;
        TransactionExecutor = transactionExecutor;
        Clock = clock;
        ContentRetentionPeriod = contentRetentionPeriod;
        OperationRetentionPeriod = operationRetentionPeriod;
    }

    public async Task<Result<CleanupPurgedContentResultDto>> ExecuteAsync(
        CleanupPurgedContentCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = new CleanupPurgedContentCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<CleanupPurgedContentResultDto>();
        }

        if (Cleaner is null || UnitOfWork is null || TransactionExecutor is null || Clock is null)
        {
            return Result.Fail<CleanupPurgedContentResultDto>(CommonError.DependencyUnavailable());
        }

        return await TransactionExecutor.ExecuteAsync(
            ExecuteInTransactionAsync,
            cancellationToken: cancellationToken);
    }

    /// <summary>
    /// 두 기준 시각을 한 번의 시계 읽기로 계산하고, 항목을 참조하는 작업 행이 남아 있으면 항목을 지울 수 없으므로
    /// 작업 행을 먼저 정리한다. 어느 쪽이 실패해도 모두 롤백한다.
    /// </summary>
    private async Task<Result<CleanupPurgedContentResultDto>> ExecuteInTransactionAsync(CancellationToken cancellationToken)
    {
        var now = Clock!.UtcNow;
        var operationsResult = await Cleaner!.DeleteCompletedOperationsAsync(now - OperationRetentionPeriod, cancellationToken);
        if (operationsResult.IsFailed)
        {
            return Result.Fail<CleanupPurgedContentResultDto>(operationsResult.Errors);
        }

        var contentResult = await Cleaner.DeleteExpiredContentAsync(now - ContentRetentionPeriod, cancellationToken);
        if (contentResult.IsFailed)
        {
            return Result.Fail<CleanupPurgedContentResultDto>(contentResult.Errors);
        }

        var saveResult = await UnitOfWork!.SaveChangesAsync(cancellationToken);
        return saveResult.IsFailed
            ? Result.Fail<CleanupPurgedContentResultDto>(saveResult.Errors)
            : Result.Ok(new CleanupPurgedContentResultDto());
    }
}
