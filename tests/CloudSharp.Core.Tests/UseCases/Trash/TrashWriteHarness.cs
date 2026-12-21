using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Domain.Folders;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.Tests.UseCases.Files;
using CloudSharp.Core.Tests.UseCases.Folders;
using CloudSharp.Core.UseCases.Trash.AdminRetries;
using CloudSharp.Core.UseCases.Trash.PurgeRequests;
using CloudSharp.Core.UseCases.Trash.RestoreRequests;
using CloudSharp.Core.UseCases.Trash.TrashRequests;
using CloudSharp.TestSupport.Fakes;
using FluentResults;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using File = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Core.Tests.UseCases.Trash;

internal sealed class TrashWriteHarness
    : IContentTreeLock, IFolderWriter, IFileWriter, IFolderHeightReader, IContentNameConflictReader
{
    public TrashWriteHarness(SpaceStatus latestSpaceStatus = SpaceStatus.Active)
    {
        SpaceReader = new FakeSpaceAuthorizationReader(Owner(Actor(), latestSpaceStatus));
        Effects = new RecordingTrashEffects(Session);
        Operations = new RecordingTrashOperations(Session, Effects);
        Transaction = new FakeTransactionExecutor(Session);
        var committedEvents = 0;
        Transaction.OnCommitted = () => committedEvents = Effects.Events.Count;
        Transaction.OnRolledBack = () => Effects.Events.RemoveRange(committedEvents, Effects.Events.Count - committedEvents);
        UnitOfWork = new FakeUnitOfWork(Session);
        UnitOfWork.BeforeSaveChanges = _ => WritesAtSave.Add((
            Operations.Adds.Count, Operations.Updates.Count, UpdatedEntryIds.Count,
            Effects.Events.Count, Effects.Audits.Count));
    }

    public AuthorizedMountContext Context { get; } = FolderTestData.WriteContext();
    public FakePersistenceSession Session { get; } = new();
    public FakeTransactionExecutor Transaction { get; }
    public FakeUnitOfWork UnitOfWork { get; }
    public FakeClock Clock { get; } = new(Now);
    public FakeSpaceAuthorizationReader SpaceReader { get; }
    public RecordingFolderReader Folders { get; } = new();
    public RecordingFileReader Files { get; } = new();
    public RecordingFolderAncestryReader Ancestry { get; } = new();
    public RecordingTrashOperations Operations { get; }
    public RecordingTrashEffects Effects { get; }
    public MountStatus CurrentMountStatus { get; set; } = MountStatus.Active;
    public bool NameConflict { get; set; }
    public int SubtreeHeight { get; set; } = 1;
    public List<(long MountId, ContentTreeLockMode Mode, int PriorScopeReads)> Locks { get; } = [];
    public List<(Folder Entry, long ExpectedVersion)> FolderUpdates { get; } = [];
    public List<(File Entry, long ExpectedVersion)> FileUpdates { get; } = [];
    public List<long> UpdatedEntryIds { get; } = [];
    public List<(long MountId, long FolderId, int MaxHeight)> HeightChecks { get; } = [];
    public List<(long MountId, long? ParentId, string NormalizedName, long? ExcludedEntryId)> NameChecks { get; } = [];
    public List<(int Added, int Updated, int Content, int Events, int Audits)> WritesAtSave { get; } = [];

    public RequestTrashUseCase RequestTrash => new(
        this, SpaceReader, Folders, Files, Ancestry, Operations, Operations, this, this,
        Effects, UnitOfWork, Transaction, Clock);

    public RequestRestoreUseCase RequestRestore => new(
        this, SpaceReader, Folders, Files, Ancestry, this, this, Operations, Operations, this, this,
        UnitOfWork, Transaction, Clock);

    public RequestPurgeUseCase RequestPurge => new(
        this, SpaceReader, Folders, Files, Ancestry, Operations, Operations, this, this,
        Effects, UnitOfWork, Transaction, Clock);

    public RetryTrashOperationUseCase Retry => new(
        Operations, Operations, Effects, UnitOfWork, Transaction, Clock);

    public void SeedFolders(params FolderReadSnapshot[] topToDeepest)
    {
        foreach (var snapshot in topToDeepest)
        {
            Folders.Seed(snapshot);
        }

        Ancestry.SeedChain(topToDeepest);
    }

    public void AssertNoWrites()
    {
        Assert.That(Operations.Adds, Is.Empty);
        Assert.That(Operations.Updates, Is.Empty);
        Assert.That(UpdatedEntryIds, Is.Empty);
        Assert.That(Effects.Events, Is.Empty);
        Assert.That(Effects.Audits, Is.Empty);
        Assert.That(UnitOfWork.SaveChangesCallCount, Is.Zero);
    }

    public void AssertNoDependencyCalls()
    {
        AssertNoWrites();
        Assert.That(Locks, Is.Empty);
        Assert.That(SpaceReader.Reads, Is.Empty);
        Assert.That(Folders.Reads, Is.Empty);
        Assert.That(Files.Reads, Is.Empty);
        Assert.That(Ancestry.Reads, Is.Empty);
        Assert.That(HeightChecks, Is.Empty);
        Assert.That(NameChecks, Is.Empty);
        Assert.That(Operations.Reads, Is.Empty);
        Assert.That(Operations.UnfinishedReads, Is.Empty);
        Assert.That(Operations.EarlierChecks, Is.Empty);
        Assert.That(Operations.WaitingReads, Is.Empty);
        Assert.That(Transaction.CommitCount, Is.Zero);
        Assert.That(Transaction.RollbackCount, Is.Zero);
    }

    public Task<Result<ContentTreeMountSnapshot?>> AcquireAsync(
        long mountId, ContentTreeLockMode mode, CancellationToken cancellationToken = default)
    {
        RequireTransaction();
        Locks.Add((mountId, mode, SpaceReader.Reads.Count + Folders.Reads.Count + Files.Reads.Count));
        return Task.FromResult(Result.Ok<ContentTreeMountSnapshot?>(new(Context.Space.SpaceId, CurrentMountStatus)));
    }

    public Task<Result> UpdateAsync(Folder folder, long expectedVersion, CancellationToken cancellationToken = default)
    {
        RequireTransaction();
        FolderUpdates.Add((FolderTestData.Copy(folder), expectedVersion));
        UpdatedEntryIds.Add(folder.Id);
        return Task.FromResult(Result.Ok());
    }

    public Task<Result> UpdateAsync(File file, long expectedVersion, CancellationToken cancellationToken = default)
    {
        RequireTransaction();
        FileUpdates.Add((FileTestData.Copy(file), expectedVersion));
        UpdatedEntryIds.Add(file.Id);
        return Task.FromResult(Result.Ok());
    }

    public Task<Result<bool>> ExceedsAsync(
        long mountId, long folderId, int maxHeight, CancellationToken cancellationToken = default)
    {
        RequireTransaction();
        HeightChecks.Add((mountId, folderId, maxHeight));
        return Task.FromResult(Result.Ok(SubtreeHeight > maxHeight));
    }

    public Task<Result<bool>> ExistsAsync(
        long mountId, long? parentFolderId, string normalizedName, long? excludedEntryId,
        CancellationToken cancellationToken = default)
    {
        RequireTransaction();
        NameChecks.Add((mountId, parentFolderId, normalizedName, excludedEntryId));
        return Task.FromResult(Result.Ok(NameConflict));
    }

    Task<Result> IFolderWriter.AddAsync(Folder folder, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Trash updates an existing folder.");

    private void RequireTransaction()
    {
        if (!Session.IsTransactionActive)
        {
            throw new InvalidOperationException("Content locks and writes require a transaction.");
        }
    }
}
