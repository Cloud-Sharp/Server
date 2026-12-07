using CloudSharp.Core.Abstractions.Auth;
using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence;
using CloudSharp.Core.Abstractions.Transactions;
using FluentResults;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.UseCases.Shares.Dtos;

namespace CloudSharp.Core.UseCases.Shares.PolicyUpdates;

public sealed class UpdateShareLinkUseCase : IUseCase<UpdateShareLinkCommand, ShareLinkResultDto>
{
    private IContentTreeLock TreeLock { get; } = null!;
    private ISpaceAuthorizationReader SpaceReader { get; } = null!;
    private IShareLinkReader Reader { get; } = null!;
    private IPasswordHasher PasswordHasher { get; } = null!;
    private IShareLinkWriter Writer { get; } = null!;
    private IShareLinkEventWriter Events { get; } = null!;
    private IUnitOfWork UnitOfWork { get; } = null!;
    private ITransactionExecutor TransactionExecutor { get; } = null!;
    private IClock Clock { get; }

    public UpdateShareLinkUseCase(IClock clock) => Clock = clock;

    internal UpdateShareLinkUseCase(
        IContentTreeLock treeLock,
        ISpaceAuthorizationReader spaceReader,
        IShareLinkReader reader,
        IPasswordHasher passwordHasher,
        IShareLinkWriter writer,
        IShareLinkEventWriter events,
        IUnitOfWork unitOfWork,
        ITransactionExecutor transactionExecutor,
        IClock clock)
    {
        TreeLock = treeLock;
        SpaceReader = spaceReader;
        Reader = reader;
        PasswordHasher = passwordHasher;
        Writer = writer;
        Events = events;
        UnitOfWork = unitOfWork;
        TransactionExecutor = transactionExecutor;
        Clock = clock;
    }

    public Task<Result<ShareLinkResultDto>> ExecuteAsync(
        UpdateShareLinkCommand input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        var validation = new UpdateShareLinkCommandValidator(Clock).Validate(input);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<ShareLinkResultDto>());
        }

        throw new NotImplementedException();
    }
}
