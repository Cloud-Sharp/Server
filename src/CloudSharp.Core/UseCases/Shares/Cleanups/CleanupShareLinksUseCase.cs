using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Common.Time;
using FluentResults;

namespace CloudSharp.Core.UseCases.Shares.Cleanups;

public sealed class CleanupShareLinksUseCase : IUseCase<CleanupShareLinksCommand, int>
{
    private static readonly TimeSpan EndedLinkRetention = TimeSpan.FromDays(90);

    private IShareLinkCleaner Cleaner { get; } = null!;
    private ITransactionExecutor TransactionExecutor { get; } = null!;
    private IClock Clock { get; } = null!;

    public CleanupShareLinksUseCase() { }

    public CleanupShareLinksUseCase(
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

        if (Cleaner is null || TransactionExecutor is null || Clock is null)
        {
            return Task.FromResult(Result.Fail<int>(CommonError.DependencyUnavailable()));
        }

        var cutoff = Clock.UtcNow - EndedLinkRetention;
        return TransactionExecutor.ExecuteAsync<int>(
            ct => Cleaner!.DeleteEndedAsync(cutoff, input.BatchSize, ct),
            cancellationToken: cancellationToken);
    }
}
