using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Time;
using FluentResults;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Shares.Dtos;

namespace CloudSharp.Core.UseCases.Shares.Revocations;

public sealed class RevokeShareLinkUseCase : IUseCase<RevokeShareLinkCommand, RevokeShareLinkResultDto>
{
    private IShareLinkReader Reader { get; } = null!;
    private IShareLinkWriter Writer { get; } = null!;
    private IShareLinkEventWriter Events { get; } = null!;
    private IUnitOfWork UnitOfWork { get; } = null!;
    private ITransactionExecutor TransactionExecutor { get; } = null!;
    private IClock Clock { get; } = null!;

    public RevokeShareLinkUseCase() { }

    internal RevokeShareLinkUseCase(
        IShareLinkReader reader,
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

    public Task<Result<RevokeShareLinkResultDto>> ExecuteAsync(
        RevokeShareLinkCommand input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        var validation = new RevokeShareLinkCommandValidator().Validate(input);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<RevokeShareLinkResultDto>());
        }

        throw new NotImplementedException();
    }
}
