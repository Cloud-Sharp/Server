using CloudSharp.Core.Abstractions.Persistence;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.Tests.UseCases.Folders;
using CloudSharp.Core.UseCases.Files.MetadataUpdates;
using CloudSharp.TestSupport.Fakes;
using FluentResults;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using static CloudSharp.Core.Tests.UseCases.Folders.FolderTestData;
using File = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Core.Tests.UseCases.Files.MetadataUpdates;

internal sealed class FileUpdateTestHarness : IContentTreeLock, IFolderAncestryReader, IContentNameConflictReader, IFileWriter
{
    private readonly FakePersistenceSession _session = new();
    private readonly Dictionary<(long MountId, long FolderId), IReadOnlyList<FolderAncestor>> _chains = [];

    public FileUpdateTestHarness(SpaceStatus currentSpaceStatus = SpaceStatus.Active)
    {
        SpaceReader = new FakeSpaceAuthorizationReader(Owner(Actor(), currentSpaceStatus));
        LockedMount = new ContentTreeMountSnapshot(Context.Space.SpaceId, MountStatus.Active);
        Annotations = new RecordingFileAnnotationReader(_session);
        UnitOfWork = new FakeUnitOfWork(_session);
        UnitOfWork.BeforeSaveChanges = _ => UpdatesAtSave.Add(Updates.Count);
        TransactionExecutor = new FakeTransactionExecutor(_session);
    }

    public AuthorizedMountContext Context { get; } = WriteContext();
    public FakeSpaceAuthorizationReader SpaceReader { get; }
    public RecordingFileReader FileReader { get; } = new();
    public RecordingFolderReader FolderReader { get; } = new();
    public RecordingFileAnnotationReader Annotations { get; }
    public RecordingMalwareScanPolicyReader ScanPolicy { get; } = new();
    public FakeUnitOfWork UnitOfWork { get; }
    public FakeTransactionExecutor TransactionExecutor { get; }
    public FakeClock Clock { get; } = new(Now);
    public ContentTreeMountSnapshot? LockedMount { get; set; }
    public bool HasNameConflict { get; set; }
    public IError? WriterFailure { get; set; }
    public List<(long MountId, ContentTreeLockMode Mode, int SpaceReads, int FileReads)> Locks { get; } = [];
    public List<(long MountId, long FolderId)> AncestryReads { get; } = [];
    public List<(long MountId, long? ParentFolderId, string NormalizedName, long? ExcludedEntryId)> ConflictChecks { get; } = [];
    public List<(File File, long ExpectedVersion)> Updates { get; } = [];
    public List<int> UpdatesAtSave { get; } = [];

    public UpdateFileUseCase UseCase =>
        new(this, SpaceReader, FileReader, FolderReader, this, this, this,
            Annotations, ScanPolicy, UnitOfWork, TransactionExecutor, Clock);

    public void SeedFolder(FolderReadSnapshot snapshot, params FolderReadSnapshot[] ancestors)
    {
        FolderReader.Seed(snapshot);
        _chains[(snapshot.Folder.MountId, snapshot.Folder.Id)] = ancestors
            .Prepend(snapshot)
            .Select(node => new FolderAncestor(node.Folder.Id, node.Folder.PublicId, node.Folder.Status))
            .ToArray();
    }

    public void AssertNoWrites()
    {
        Assert.That(Updates, Is.Empty);
        Assert.That(UnitOfWork.SaveChangesCallCount, Is.Zero);
    }

    public void AssertNoDependenciesCalled()
    {
        Assert.That(Locks, Is.Empty);
        Assert.That(SpaceReader.Reads, Is.Empty);
        Assert.That(FileReader.Reads, Is.Empty);
        Assert.That(FolderReader.Reads, Is.Empty);
        Assert.That(AncestryReads, Is.Empty);
        Assert.That(ConflictChecks, Is.Empty);
        Assert.That(Annotations.Reads, Is.Empty);
        Assert.That(ScanPolicy.ReadCount, Is.Zero);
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
        Locks.Add((mountId, mode, SpaceReader.Reads.Count, FileReader.Reads.Count));
        return Task.FromResult(Result.Ok(LockedMount));
    }

    public Task<Result<IReadOnlyList<FolderAncestor>>> ReadAsync(
        long mountId,
        long folderId,
        CancellationToken cancellationToken = default)
    {
        RequireTransaction();
        AncestryReads.Add((mountId, folderId));
        return Task.FromResult(Result.Ok(_chains.GetValueOrDefault((mountId, folderId)) ?? []));
    }

    public Task<Result<bool>> ExistsAsync(
        long mountId,
        long? parentFolderId,
        string normalizedName,
        long? excludedEntryId,
        CancellationToken cancellationToken = default)
    {
        RequireTransaction();
        ConflictChecks.Add((mountId, parentFolderId, normalizedName, excludedEntryId));
        return Task.FromResult(Result.Ok(HasNameConflict));
    }

    public Task<Result> UpdateAsync(File file, long expectedVersion, CancellationToken cancellationToken = default)
    {
        RequireTransaction();
        Updates.Add((FileTestData.Copy(file), expectedVersion));
        return Task.FromResult(WriterFailure is { } failure ? Result.Fail(failure) : Result.Ok());
    }

    private void RequireTransaction()
    {
        if (!_session.IsTransactionActive)
        {
            throw new InvalidOperationException("File update persistence calls require an active transaction.");
        }
    }
}
