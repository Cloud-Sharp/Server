using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using CloudSharp.Core.Abstractions.Persistence.Trash;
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

        if (Cleaner is null || ShareLinkCleaner is null || UnitOfWork is null || TransactionExecutor is null
            || Clock is null)
        {
            return Result.Fail<CleanupPurgedContentResultDto>(CommonError.DependencyUnavailable());
        }

        return await TransactionExecutor.ExecuteAsync(
            ExecuteInTransactionAsync,
            cancellationToken: cancellationToken);
    }

    /// <summary>
    /// 두 기준 시각을 한 번의 시계 읽기로 계산한다. 작업 행과 공유 링크 행이 항목을 RESTRICT로 참조하므로
    /// 작업 행, 같은 기준 시각의 영구 삭제 항목을 대상으로 한 링크, 항목 순서로 지운다. 어느 쪽이 실패해도 모두 롤백한다.
    /// </summary>
    private async Task<Result<CleanupPurgedContentResultDto>> ExecuteInTransactionAsync(CancellationToken cancellationToken)
    {
        var now = Clock!.UtcNow;
        var contentCutoff = now - ContentRetentionPeriod;
        var operationsResult = await Cleaner!.DeleteCompletedOperationsAsync(now - OperationRetentionPeriod, cancellationToken);
        if (operationsResult.IsFailed)
        {
            return Result.Fail<CleanupPurgedContentResultDto>(operationsResult.Errors);
        }

        var shareLinksResult = await ShareLinkCleaner!.DeleteForPurgedContentAsync(contentCutoff, cancellationToken);
        if (shareLinksResult.IsFailed)
        {
            return Result.Fail<CleanupPurgedContentResultDto>(shareLinksResult.Errors);
        }

        var contentResult = await Cleaner.DeleteExpiredContentAsync(contentCutoff, cancellationToken);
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
