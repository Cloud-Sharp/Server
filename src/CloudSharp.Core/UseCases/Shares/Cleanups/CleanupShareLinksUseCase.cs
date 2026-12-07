using CloudSharp.Core.Abstractions.Persistence;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Time;
using FluentResults;
using CloudSharp.Core.Common.Results;

namespace CloudSharp.Core.UseCases.Shares.Cleanups;

public sealed class CleanupShareLinksUseCase : IUseCase<CleanupShareLinksCommand, int>
{
    private IShareLinkCleaner Cleaner { get; } = null!;
    private ITransactionExecutor TransactionExecutor { get; } = null!;
    private IClock Clock { get; } = null!;

    public CleanupShareLinksUseCase() { }

    internal CleanupShareLinksUseCase(
        IShareLinkCleaner cleaner,
        ITransactionExecutor transactionExecutor,
        IClock clock)
    {
        Cleaner = cleaner;
        TransactionExecutor = transactionExecutor;
        Clock = clock;
    }

    public Task<Result<int>> ExecuteAsync(
        CleanupShareLinksCommand input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        var validation = new CleanupShareLinksCommandValidator().Validate(input);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<int>());
        }

        throw new NotImplementedException();
    }
}
