using CloudSharp.Core.Abstractions.Auth;
using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Tokens;
using FluentResults;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.UseCases.Shares.Dtos;

namespace CloudSharp.Core.UseCases.Shares.Creations;

public sealed class CreateShareLinkUseCase : IUseCase<CreateShareLinkCommand, CreateShareLinkResultDto>
{
    private IContentTreeLock TreeLock { get; } = null!;
    private ISpaceAuthorizationReader SpaceReader { get; } = null!;
    private IUserRepository UserRepository { get; } = null!;
    private IFolderReader FolderReader { get; } = null!;
    private IFolderAncestryReader AncestryReader { get; } = null!;
    private IFileAccessReader FileReader { get; } = null!;
    private IMalwareScanPolicyReader ScanPolicyReader { get; } = null!;
    private ITokenIssuer TokenIssuer { get; } = null!;
    private IPasswordHasher PasswordHasher { get; } = null!;
    private IShareLinkWriter Writer { get; } = null!;
    private IShareLinkEventWriter Events { get; } = null!;
    private IUnitOfWork UnitOfWork { get; } = null!;
    private ITransactionExecutor TransactionExecutor { get; } = null!;
    private IClock Clock { get; }

    public CreateShareLinkUseCase(IClock clock) => Clock = clock;

    internal CreateShareLinkUseCase(
        IContentTreeLock treeLock,
        ISpaceAuthorizationReader spaceReader,
        IUserRepository userRepository,
        IFolderReader folderReader,
        IFolderAncestryReader ancestryReader,
        IFileAccessReader fileReader,
        IMalwareScanPolicyReader scanPolicyReader,
        ITokenIssuer tokenIssuer,
        IPasswordHasher passwordHasher,
        IShareLinkWriter writer,
        IShareLinkEventWriter events,
        IUnitOfWork unitOfWork,
        ITransactionExecutor transactionExecutor,
        IClock clock)
    {
        TreeLock = treeLock;
        SpaceReader = spaceReader;
        UserRepository = userRepository;
        FolderReader = folderReader;
        AncestryReader = ancestryReader;
        FileReader = fileReader;
        ScanPolicyReader = scanPolicyReader;
        TokenIssuer = tokenIssuer;
        PasswordHasher = passwordHasher;
        Writer = writer;
        Events = events;
        UnitOfWork = unitOfWork;
        TransactionExecutor = transactionExecutor;
        Clock = clock;
    }

    public Task<Result<CreateShareLinkResultDto>> ExecuteAsync(
        CreateShareLinkCommand input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        var validation = new CreateShareLinkCommandValidator(Clock).Validate(input);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<CreateShareLinkResultDto>());
        }

        throw new NotImplementedException();
    }
}
