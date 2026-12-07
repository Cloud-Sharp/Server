using CloudSharp.Core.Abstractions.Auth;
using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Common.Tokens;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.Tests.UseCases.Files;
using CloudSharp.Core.Tests.UseCases.Folders;
using CloudSharp.Core.UseCases.Shares.Activations;
using CloudSharp.Core.UseCases.Shares.Creations;
using CloudSharp.Core.UseCases.Shares.Disables;
using CloudSharp.Core.UseCases.Shares.Expirations;
using CloudSharp.Core.UseCases.Shares.PolicyUpdates;
using CloudSharp.Core.UseCases.Shares.Revocations;
using CloudSharp.TestSupport.Fakes;
using FluentResults;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;

namespace CloudSharp.Core.Tests.UseCases.Shares;

internal sealed class ShareWriteHarness : IContentTreeLock
{
    private readonly FakePersistenceSession _session = new();

    public ShareWriteHarness(SpaceStatus latestSpaceStatus = SpaceStatus.Active, bool canDownload = true)
    {
        Context = ShareTestData.Authorize(canDownload);
        SpaceReader = new FakeSpaceAuthorizationReader(ShareTestData.MemberSnapshot(canDownload, latestSpaceStatus));
        Store = new RecordingShareLinkStore(_session);
        UnitOfWork = new FakeUnitOfWork(_session);
        UnitOfWork.BeforeSaveChanges = _ => WritesAtSave.Add((Store.Adds.Count, Store.Updates.Count, Store.Events.Count));
        Transaction = new FakeTransactionExecutor(_session);
        PasswordHasher = new TransactionAwarePasswordHasher(_session);
        TokenIssuer = new TransactionAwareTokenIssuer(_session);
        Users.FoundByIdUser = User(Context.Space.UserId);
    }

    public AuthorizedMountContext Context { get; }
    public FakeClock Clock { get; } = new(Now);
    public FakeUnitOfWork UnitOfWork { get; }
    public FakeTransactionExecutor Transaction { get; }
    public FakeSpaceAuthorizationReader SpaceReader { get; }
    public FakeUserRepository Users { get; } = new();
    public RecordingShareLinkStore Store { get; }
    public RecordingFolderReader Folders { get; } = new();
    public RecordingFolderAncestryReader Ancestry { get; } = new();
    public RecordingFileAccessReader Files { get; } = new();
    public RecordingMalwareScanPolicyReader Scan { get; } = new();
    public TransactionAwarePasswordHasher PasswordHasher { get; }
    public TransactionAwareTokenIssuer TokenIssuer { get; }
    public MountStatus LatestMountStatus { get; set; } = MountStatus.Active;
    public List<(long MountId, ContentTreeLockMode Mode)> Locks { get; } = [];
    public List<(int Adds, int Updates, int Events)> WritesAtSave { get; } = [];

    public CreateShareLinkUseCase Create => new(this, SpaceReader, Users, Folders, Ancestry, Files, Scan, TokenIssuer,
        PasswordHasher, Store, Store, UnitOfWork, Transaction, Clock);

    public UpdateShareLinkUseCase Update => new(this, SpaceReader, Store, PasswordHasher, Store, Store, UnitOfWork,
        Transaction, Clock);

    public DisableShareLinkUseCase Disable => new(Store, Store, Store, UnitOfWork, Transaction, Clock);

    public ActivateShareLinkUseCase Activate => new(this, SpaceReader, Store, Store, Store, UnitOfWork, Transaction, Clock);

    public RevokeShareLinkUseCase Revoke => new(Store, Store, Store, UnitOfWork, Transaction, Clock);

    public ExpireShareLinksUseCase Expire => new(Store, Store, Store, UnitOfWork, Transaction, Clock);

    public void SeedFolders(params FolderReadSnapshot[] chain)
    {
        foreach (var snapshot in chain)
        {
            Folders.Seed(snapshot);
        }

        Ancestry.SeedChain(chain);
    }

    public Task<Result<ContentTreeMountSnapshot?>> AcquireAsync(
        long mountId, ContentTreeLockMode mode, CancellationToken cancellationToken = default)
    {
        if (!_session.IsTransactionActive)
        {
            throw new InvalidOperationException("Acquiring the Mount lock requires an active transaction.");
        }

        Locks.Add((mountId, mode));
        return Task.FromResult(Result.Ok<ContentTreeMountSnapshot?>(new(SpaceId, LatestMountStatus)));
    }

    public void AssertNoWrites()
    {
        Assert.That(Store.Adds, Is.Empty);
        Assert.That(Store.Updates, Is.Empty);
        Assert.That(Store.Events, Is.Empty);
        Assert.That(UnitOfWork.SaveChangesCallCount, Is.Zero);
    }

    public void AssertCommitted()
    {
        Assert.That(Transaction.CommitCount, Is.EqualTo(1));
        Assert.That(Transaction.RollbackCount, Is.Zero);
    }

    public void AssertRolledBack()
    {
        Assert.That(Transaction.CommitCount, Is.Zero);
        Assert.That(Transaction.RollbackCount, Is.EqualTo(1));
    }
}

/// <summary>비밀번호 해시가 트랜잭션 밖에서 계산되는지 기록한다. 해시 값은 <see cref="FakePasswordHasher"/>와 같다.</summary>
internal sealed class TransactionAwarePasswordHasher(FakePersistenceSession session) : IPasswordHasher
{
    private readonly FakePasswordHasher _inner = new();

    public IReadOnlyList<string> HashedInputs => _inner.HashedInputs;
    public IReadOnlyList<string> VerifiedInputs => _inner.VerifiedInputs;
    public List<bool> HashedInTransaction { get; } = [];

    public string Hash(string password)
    {
        HashedInTransaction.Add(session.IsTransactionActive);
        return _inner.Hash(password);
    }

    public bool Verify(string hashedPassword, string password) => _inner.Verify(hashedPassword, password);
}

/// <summary>공유 token이 트랜잭션 밖에서 발급되는지 기록한다. 발급 값은 <see cref="FakeTokenIssuer"/>와 같다.</summary>
internal sealed class TransactionAwareTokenIssuer(FakePersistenceSession session) : ITokenIssuer
{
    private readonly FakeTokenIssuer _inner = new();

    public IReadOnlyList<IssuedToken> IssuedTokens => _inner.IssuedTokens;
    public List<bool> IssuedInTransaction { get; } = [];

    public IssuedToken Issue(TokenKind kind)
    {
        IssuedInTransaction.Add(session.IsTransactionActive);
        return _inner.Issue(kind);
    }
}
