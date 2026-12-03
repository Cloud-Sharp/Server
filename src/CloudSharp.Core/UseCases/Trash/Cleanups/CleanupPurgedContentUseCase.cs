using CloudSharp.Core.Abstractions.Persistence;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.UseCases.Trash.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Trash.Cleanups;

public sealed class CleanupPurgedContentUseCase : IUseCase<CleanupPurgedContentCommand, CleanupPurgedContentResultDto>
{
    private IPurgedContentCleaner Cleaner { get; } = null!;
    private IUnitOfWork UnitOfWork { get; } = null!;
    private ITransactionExecutor TransactionExecutor { get; } = null!;
    private IClock Clock { get; } = null!;
    private TimeSpan ContentRetentionPeriod { get; }
    private TimeSpan OperationRetentionPeriod { get; }

    public CleanupPurgedContentUseCase() { }

    internal CleanupPurgedContentUseCase(
        IPurgedContentCleaner cleaner,
        IUnitOfWork unitOfWork,
        ITransactionExecutor transactionExecutor,
        IClock clock,
        TimeSpan contentRetentionPeriod,
        TimeSpan operationRetentionPeriod)
    {
        Cleaner = cleaner;
        UnitOfWork = unitOfWork;
        TransactionExecutor = transactionExecutor;
        Clock = clock;
        ContentRetentionPeriod = contentRetentionPeriod;
        OperationRetentionPeriod = operationRetentionPeriod;
    }

    public Task<Result<CleanupPurgedContentResultDto>> ExecuteAsync(
        CleanupPurgedContentCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = new CleanupPurgedContentCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<CleanupPurgedContentResultDto>());
        }

        throw new NotImplementedException();
    }
}
