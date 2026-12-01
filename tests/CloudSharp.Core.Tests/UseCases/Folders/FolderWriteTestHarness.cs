using CloudSharp.Core.Abstractions.Persistence;
using CloudSharp.Core.Domain.Folders;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.UseCases.Folders.Creations;
using CloudSharp.Core.UseCases.Folders.MetadataUpdates;
using CloudSharp.TestSupport.Fakes;
using FluentResults;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;

namespace CloudSharp.Core.Tests.UseCases.Folders;

internal sealed class FolderWriteTestHarness
    : IContentTreeLock, IFolderAncestryReader, IFolderHeightReader, IContentNameConflictReader, IFolderWriter
{
    private readonly FakePersistenceSession _session = new();
    private readonly Dictionary<(long MountId, long FolderId), IReadOnlyList<FolderAncestor>> _chains = [];

    public FolderWriteTestHarness(SpaceStatus currentSpaceStatus = SpaceStatus.Active)
    {
        Context = FolderTestData.WriteContext();
        SpaceReader = new FakeSpaceAuthorizationReader(Owner(Actor(), currentSpaceStatus));
        LockedMount = new ContentTreeMountSnapshot(Context.Space.SpaceId, MountStatus.Active);
        UnitOfWork = new FakeUnitOfWork(_session);
        UnitOfWork.BeforeSaveChanges = _ => WritesAtSave.Add(AddedFolders.Count + UpdatedFolders.Count);
        TransactionExecutor = new FakeTransactionExecutor(_session);
    }

    public AuthorizedMountContext Context { get; }
    public FakeSpaceAuthorizationReader SpaceReader { get; }
    public RecordingFolderReader FolderReader { get; } = new();
    public FakeUnitOfWork UnitOfWork { get; }
    public FakeTransactionExecutor TransactionExecutor { get; }
    public FakeClock Clock { get; } = new(Now);
    public ContentTreeMountSnapshot? LockedMount { get; set; }
    public bool HasNameConflict { get; set; }
    public IError? WriterFailure { get; set; }

    /// <summary>옮기는 폴더 자신을 1로 센 하위 폴더 트리의 높이다.</summary>
    public int SubtreeHeight { get; set; } = 1;
    public IError? HeightReadFailure { get; set; }
    public List<(long MountId, ContentTreeLockMode Mode, int SpaceReads, int FolderReads)> Locks { get; } = [];
    public List<(long MountId, long FolderId, int MaxHeight)> HeightChecks { get; } = [];
    public List<(long MountId, long? ParentFolderId, string NormalizedName, long? ExcludedEntryId)> ConflictChecks { get; } = [];
    public List<Folder> AddedFolders { get; } = [];
    public List<(Folder Folder, long ExpectedVersion)> UpdatedFolders { get; } = [];
    public List<int> WritesAtSave { get; } = [];

    public CreateFolderUseCase CreateUseCase =>
        new(this, SpaceReader, FolderReader, this, this, this, UnitOfWork, TransactionExecutor, Clock);

    public UpdateFolderUseCase UpdateUseCase =>
        new(this, SpaceReader, FolderReader, this, this, this, this, UnitOfWork, TransactionExecutor, Clock);

    public void SeedFolder(FolderReadSnapshot snapshot, params FolderReadSnapshot[] ancestors)
    {
        FolderReader.Seed(snapshot);
        _chains[(snapshot.Folder.MountId, snapshot.Folder.Id)] = ancestors
            .Prepend(snapshot)
            .Select(node => new FolderAncestor(node.Folder.Id, node.Folder.PublicId, node.Folder.Status))
            .ToArray();
    }

    /// <summary>Mount 최상위부터 <paramref name="depth"/>단계까지의 사슬을 등록하고 위에서부터 차례로 반환한다.</summary>
    public IReadOnlyList<FolderReadSnapshot> SeedChain(int depth)
    {
        var chain = FolderTestData.Chain(depth);
        SeedFolder(chain[^1], chain.Reverse().Skip(1).ToArray());
        return chain;
    }

    public void AssertNoWrites()
    {
        Assert.That(AddedFolders, Is.Empty);
        Assert.That(UpdatedFolders, Is.Empty);
        Assert.That(UnitOfWork.SaveChangesCallCount, Is.Zero);
    }

    public void AssertNoDependenciesCalled()
    {
        Assert.That(Locks, Is.Empty);
        Assert.That(SpaceReader.Reads, Is.Empty);
        Assert.That(FolderReader.Reads, Is.Empty);
        Assert.That(HeightChecks, Is.Empty);
        Assert.That(ConflictChecks, Is.Empty);
        AssertNoWrites();
        Assert.That(TransactionExecutor.CommitCount, Is.Zero);
        Assert.That(TransactionExecutor.RollbackCount, Is.Zero);
    }

    public void AssertRolledBack()
    {
        Assert.That(TransactionExecutor.CommitCount, Is.Zero);
        Assert.That(TransactionExecutor.RollbackCount, Is.EqualTo(1));
    }

    public Task<Result<ContentTreeMountSnapshot?>> AcquireAsync(
        long mountId,
        ContentTreeLockMode mode,
        CancellationToken cancellationToken = default)
    {
        RequireTransaction();
        Locks.Add((mountId, mode, SpaceReader.Reads.Count, FolderReader.Reads.Count));
        return Task.FromResult(Result.Ok(LockedMount));
    }

    public Task<Result<IReadOnlyList<FolderAncestor>>> ReadAsync(
        long mountId,
        long folderId,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(Result.Ok(_chains[(mountId, folderId)]));

    public Task<Result<bool>> ExceedsAsync(
        long mountId,
        long folderId,
        int maxHeight,
        CancellationToken cancellationToken = default)
    {
        RequireTransaction();
        HeightChecks.Add((mountId, folderId, maxHeight));
        return Task.FromResult(HeightReadFailure is { } failure
            ? Result.Fail<bool>(failure)
            : Result.Ok(SubtreeHeight > maxHeight));
    }

    public Task<Result<bool>> ExistsAsync(
        long mountId,
        long? parentFolderId,
        string normalizedName,
        long? excludedEntryId,
        CancellationToken cancellationToken = default)
    {
        ConflictChecks.Add((mountId, parentFolderId, normalizedName, excludedEntryId));
        return Task.FromResult(Result.Ok(HasNameConflict));
    }

    public Task<Result> AddAsync(Folder folder, CancellationToken cancellationToken = default)
    {
        RequireTransaction();
        AddedFolders.Add(FolderTestData.Copy(folder));
        return Task.FromResult(WriterFailure is { } failure ? Result.Fail(failure) : Result.Ok());
    }

    public Task<Result> UpdateAsync(Folder folder, long expectedVersion, CancellationToken cancellationToken = default)
    {
        RequireTransaction();
        UpdatedFolders.Add((FolderTestData.Copy(folder), expectedVersion));
        return Task.FromResult(WriterFailure is { } failure ? Result.Fail(failure) : Result.Ok());
    }

    private void RequireTransaction()
    {
        if (!_session.IsTransactionActive)
        {
            throw new InvalidOperationException("The port requires an active transaction.");
        }
    }
}
