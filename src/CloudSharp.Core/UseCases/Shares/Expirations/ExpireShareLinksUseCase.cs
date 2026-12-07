using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Time;
using FluentResults;
using CloudSharp.Core.Common.Results;

namespace CloudSharp.Core.UseCases.Shares.Expirations;

public sealed class ExpireShareLinksUseCase : IUseCase<ExpireShareLinksCommand, int>
{
    private IShareLinkMaintenanceReader Reader { get; } = null!;
    private IShareLinkWriter Writer { get; } = null!;
    private IShareLinkEventWriter Events { get; } = null!;
    private IUnitOfWork UnitOfWork { get; } = null!;
    private ITransactionExecutor TransactionExecutor { get; } = null!;
    private IClock Clock { get; } = null!;

    public ExpireShareLinksUseCase() { }

    internal ExpireShareLinksUseCase(
        IShareLinkMaintenanceReader reader,
        IShareLinkWriter writer,
        IShareLinkEventWriter events,
        IUnitOfWork unitOfWork,
        ITransactionExecutor transactionExecutor,
        IClock clock)
    {
        Reader = reader;
        Writer = writer;
        Events = events;
        UnitOfWork = unitOfWork;
        TransactionExecutor = transactionExecutor;
        Clock = clock;
    }

    public Task<Result<int>> ExecuteAsync(
        ExpireShareLinksCommand input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        var validation = new ExpireShareLinksCommandValidator().Validate(input);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<int>());
        }

        throw new NotImplementedException();
    }
}
