using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Time;
using FluentResults;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Shares.Dtos;

namespace CloudSharp.Core.UseCases.Shares.Activations;

public sealed class ActivateShareLinkUseCase : IUseCase<ActivateShareLinkCommand, ShareLinkResultDto>
{
    private IContentTreeLock TreeLock { get; } = null!;
    private ISpaceAuthorizationReader SpaceReader { get; } = null!;
    private IShareLinkReader Reader { get; } = null!;
    private IShareLinkWriter Writer { get; } = null!;
    private IShareLinkEventWriter Events { get; } = null!;
    private IUnitOfWork UnitOfWork { get; } = null!;
    private ITransactionExecutor TransactionExecutor { get; } = null!;
    private IClock Clock { get; } = null!;

    public ActivateShareLinkUseCase() { }

    internal ActivateShareLinkUseCase(
        IContentTreeLock treeLock,
        ISpaceAuthorizationReader spaceReader,
        IShareLinkReader reader,
        IShareLinkWriter writer,
        IShareLinkEventWriter events,
        IUnitOfWork unitOfWork,
        ITransactionExecutor transactionExecutor,
        IClock clock)
    {
        TreeLock = treeLock;
        SpaceReader = spaceReader;
        Reader = reader;
        Writer = writer;
        Events = events;
        UnitOfWork = unitOfWork;
        TransactionExecutor = transactionExecutor;
        Clock = clock;
    }

    public Task<Result<ShareLinkResultDto>> ExecuteAsync(
        ActivateShareLinkCommand input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        var validation = new ActivateShareLinkCommandValidator().Validate(input);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<ShareLinkResultDto>());
        }

        throw new NotImplementedException();
    }
}
