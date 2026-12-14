using System.Data;
using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.Tests.UseCases.Folders;
using CloudSharp.Core.UseCases.Files.AdminDetails;
using CloudSharp.Core.UseCases.Files.AdminListings;
using CloudSharp.Core.UseCases.Files.MalwareReleases;
using CloudSharp.TestSupport.Fakes;
using FluentResults;
using NUnit.Framework;
using ContentFile = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Core.Tests.UseCases.Files;

internal sealed record RecordedAdminFileUpdate(ContentFile File, long ExpectedVersion);
internal sealed record RecordedMalwareReleaseAudit(FileMalwareReleaseAudit Audit);
internal sealed record RecordedMalwareReleasedEvent(Guid FilePublicId, DateTimeOffset ReleasedAt);

internal sealed class AdminFileTestHarness
{
    private readonly FakePersistenceSession _session = new();

    public AdminFileTestHarness()
    {
        Files = new RecordingAdminFileReader(this, _session);
        Ancestry = new RecordingAdminFolderAncestryReader(this, _session);
        Annotations = new RecordingAdminFileAnnotationReader(this, _session);
        ScanPolicy = new RecordingAdminMalwareScanPolicyReader(this, _session);
        FileWriter = new RecordingAdminFileWriter(this, _session);
        AuditWriter = new RecordingMalwareReleaseAuditWriter(this, _session);
        ReleasedEventWriter = new RecordingMalwareReleasedEventWriter(this, _session);
        UnitOfWork = new FakeUnitOfWork(_session);
        UnitOfWork.BeforeSaveChanges = _ =>
        {
            Record("save");
            WritesAtSave.Add((FileWriter.Updates.Count, AuditWriter.Audits.Count, ReleasedEventWriter.Events.Count));
        };
        TransactionExecutor = new RecordingAdminTransactionExecutor(this, new FakeTransactionExecutor(_session));
    }

    public RecordingAdminFileReader Files { get; }
    public RecordingAdminFolderAncestryReader Ancestry { get; }
    public RecordingAdminFileAnnotationReader Annotations { get; }
    public RecordingAdminMalwareScanPolicyReader ScanPolicy { get; }
    public RecordingAdminFileWriter FileWriter { get; }
    public RecordingMalwareReleaseAuditWriter AuditWriter { get; }
    public RecordingMalwareReleasedEventWriter ReleasedEventWriter { get; }
    public FakeUnitOfWork UnitOfWork { get; }
    public RecordingAdminTransactionExecutor TransactionExecutor { get; }
    public FakeClock Clock { get; } = new(AdminFileTestData.Now);
    public List<string> Calls { get; } = [];
    public List<(int Files, int Audits, int Events)> WritesAtSave { get; } = [];

    public ListAdminFilesUseCase List => new(Files);
    public GetAdminFileUseCase Get => new(Files, Ancestry, Annotations, ScanPolicy);
    public ReleaseFileMalwareUseCase Release => new(
        Files, Ancestry, Annotations, ScanPolicy, FileWriter, AuditWriter, ReleasedEventWriter,
        UnitOfWork, TransactionExecutor, Clock);

    public void Seed(AdminFileReadSnapshot snapshot) => Files.Seed(snapshot);

    public void AssertNoDependencyCalls()
    {
        Assert.That(Calls, Is.Empty);
        Assert.That(TransactionExecutor.ExecutionCount, Is.Zero);
        AssertNoWrites();
    }

    public void AssertNoWrites()
    {
        Assert.That(FileWriter.Updates, Is.Empty);
        Assert.That(AuditWriter.Audits, Is.Empty);
        Assert.That(ReleasedEventWriter.Events, Is.Empty);
        Assert.That(UnitOfWork.SaveChangesCallCount, Is.Zero);
    }

    public void AssertNoDetailProjection()
    {
        Assert.That(Ancestry.Reads, Is.Empty);
        Assert.That(Annotations.Reads, Is.Empty);
        Assert.That(ScanPolicy.ReadCount, Is.Zero);
    }

    public void AssertRolledBack()
    {
        Assert.That(TransactionExecutor.CommitCount, Is.Zero);
        Assert.That(TransactionExecutor.RollbackCount, Is.EqualTo(1));
    }

    public void AssertCommitted()
    {
        Assert.That(TransactionExecutor.CommitCount, Is.EqualTo(1));
        Assert.That(TransactionExecutor.RollbackCount, Is.Zero);
    }

    internal void Record(string call) => Calls.Add(call);
}

internal sealed class RecordingAdminFileReader(AdminFileTestHarness owner, FakePersistenceSession session) : IAdminFileReader
{
    private readonly Dictionary<Guid, AdminFileReadSnapshot> _files = [];

    public List<Guid> FindReads { get; } = [];
    public List<(FileScanStatus ScanStatus, bool? Released, string? Cursor, int Limit)> PageReads { get; } = [];
    public List<bool> FindTransactionStates { get; } = [];
    public Queue<Result<AdminFileReadPage>> PageOutcomes { get; } = new();
    public IError? FindFailure { get; set; }

    public void Seed(AdminFileReadSnapshot snapshot) => _files[snapshot.File.PublicId] = Copy(snapshot);

    public Task<Result<AdminFileReadSnapshot?>> FindByPublicIdAsync(
        Guid filePublicId,
        CancellationToken cancellationToken = default)
    {
        owner.Record("file.find");
        FindReads.Add(filePublicId);
        FindTransactionStates.Add(session.IsTransactionActive);
        if (FindFailure is { } failure)
        {
            return Task.FromResult(Result.Fail<AdminFileReadSnapshot?>(failure));
        }

        var snapshot = _files.GetValueOrDefault(filePublicId);
        return Task.FromResult(Result.Ok(snapshot is null ? null : Copy(snapshot)));
    }

    public Task<Result<AdminFileReadPage>> ReadAsync(
        FileScanStatus scanStatus,
        bool? released,
        string? cursor,
        int limit,
        CancellationToken cancellationToken = default)
    {
        owner.Record("file.page");
        PageReads.Add((scanStatus, released, cursor, limit));
        return Task.FromResult(PageOutcomes.Count > 0
            ? PageOutcomes.Dequeue()
            : Result.Ok(new AdminFileReadPage([], null)));
    }

    private static AdminFileReadSnapshot Copy(AdminFileReadSnapshot snapshot) =>
        snapshot with { File = FileTestData.Copy(snapshot.File) };
}

internal sealed class RecordingAdminFolderAncestryReader(AdminFileTestHarness owner, FakePersistenceSession session)
    : IFolderAncestryReader
{
    private readonly Dictionary<(long MountId, long FolderId), IReadOnlyList<FolderAncestor>> _chains = [];

    public List<(long MountId, long FolderId)> Reads { get; } = [];
    public List<bool> TransactionStates { get; } = [];
    public IError? Failure { get; set; }

    public void SeedChain(IReadOnlyList<FolderReadSnapshot> topToDeepest)
    {
        for (var index = 0; index < topToDeepest.Count; index++)
        {
            var folder = topToDeepest[index];
            _chains[(folder.Folder.MountId, folder.Folder.Id)] =
                FolderTestData.AncestorChain(folder, topToDeepest.Take(index).Reverse());
        }
    }

    public void Seed(long mountId, long folderId, IReadOnlyList<FolderAncestor> chain) =>
        _chains[(mountId, folderId)] = chain;

    public Task<Result<IReadOnlyList<FolderAncestor>>> ReadAsync(
        long mountId,
        long folderId,
        CancellationToken cancellationToken = default)
    {
        owner.Record("ancestry.read");
        Reads.Add((mountId, folderId));
        TransactionStates.Add(session.IsTransactionActive);
        return Task.FromResult(Failure is { } failure
            ? Result.Fail<IReadOnlyList<FolderAncestor>>(failure)
            : Result.Ok(_chains.GetValueOrDefault((mountId, folderId)) ?? []));
    }
}

internal sealed class RecordingAdminFileAnnotationReader(AdminFileTestHarness owner, FakePersistenceSession session)
    : IFileAnnotationReader
{
    private readonly RecordingFileAnnotationReader _inner = new();

    public IReadOnlyList<long[]> Reads => _inner.Reads;
    public List<bool> TransactionStates { get; } = [];
    public IError? Failure { get => _inner.Failure; set => _inner.Failure = value; }

    public void Seed(long fileId, FileAnnotationSnapshot annotation) => _inner.Seed(fileId, annotation);

    public Task<Result<IReadOnlyDictionary<long, FileAnnotationSnapshot>>> ReadAsync(
        IReadOnlyCollection<long> fileIds,
        CancellationToken cancellationToken = default)
    {
        owner.Record("annotations.read");
        TransactionStates.Add(session.IsTransactionActive);
        return _inner.ReadAsync(fileIds, cancellationToken);
    }
}

internal sealed class RecordingAdminMalwareScanPolicyReader(AdminFileTestHarness owner, FakePersistenceSession session)
    : IMalwareScanPolicyReader
{
    private readonly RecordingMalwareScanPolicyReader _inner = new();

    public MalwareScanPolicy Policy { get => _inner.Policy; set => _inner.Policy = value; }
    public int ReadCount => _inner.ReadCount;
    public List<bool> TransactionStates { get; } = [];
    public IError? Failure { get => _inner.Failure; set => _inner.Failure = value; }

    public Task<Result<MalwareScanPolicy>> ReadAsync(CancellationToken cancellationToken = default)
    {
        owner.Record("scan-policy.read");
        TransactionStates.Add(session.IsTransactionActive);
        return _inner.ReadAsync(cancellationToken);
    }
}

internal sealed class RecordingAdminFileWriter(AdminFileTestHarness owner, FakePersistenceSession session) : IFileWriter
{
    public List<RecordedAdminFileUpdate> Updates { get; } = [];
    public IError? Failure { get; set; }

    public Task<Result> UpdateAsync(
        ContentFile file,
        long expectedVersion,
        CancellationToken cancellationToken = default)
    {
        RequireTransaction(session);
        owner.Record("file.update");
        Updates.Add(new RecordedAdminFileUpdate(FileTestData.Copy(file), expectedVersion));
        return Task.FromResult(Failure is { } failure ? Result.Fail(failure) : Result.Ok());
    }

    private static void RequireTransaction(FakePersistenceSession session)
    {
        if (!session.IsTransactionActive)
        {
            throw new InvalidOperationException("The file update requires an active transaction.");
        }
    }
}

internal sealed class RecordingMalwareReleaseAuditWriter(AdminFileTestHarness owner, FakePersistenceSession session)
    : IFileMalwareReleaseAuditWriter
{
    public List<RecordedMalwareReleaseAudit> Audits { get; } = [];
    public IError? Failure { get; set; }

    public Task<Result> RecordReleaseAsync(
        FileMalwareReleaseAudit audit,
        CancellationToken cancellationToken = default)
    {
        RequireTransaction(session);
        owner.Record("audit.record");
        Audits.Add(new RecordedMalwareReleaseAudit(audit));
        return Task.FromResult(Failure is { } failure ? Result.Fail(failure) : Result.Ok());
    }

    private static void RequireTransaction(FakePersistenceSession session)
    {
        if (!session.IsTransactionActive)
        {
            throw new InvalidOperationException("The audit record requires an active transaction.");
        }
    }
}

internal sealed class RecordingMalwareReleasedEventWriter(AdminFileTestHarness owner, FakePersistenceSession session)
    : IFileMalwareReleasedEventWriter
{
    public List<RecordedMalwareReleasedEvent> Events { get; } = [];
    public IError? Failure { get; set; }

    public Task<Result> AddAsync(
        Guid filePublicId,
        DateTimeOffset releasedAt,
        CancellationToken cancellationToken = default)
    {
        RequireTransaction(session);
        owner.Record("outbox.add");
        Events.Add(new RecordedMalwareReleasedEvent(filePublicId, releasedAt));
        return Task.FromResult(Failure is { } failure ? Result.Fail(failure) : Result.Ok());
    }

    private static void RequireTransaction(FakePersistenceSession session)
    {
        if (!session.IsTransactionActive)
        {
            throw new InvalidOperationException("The Outbox record requires an active transaction.");
        }
    }
}

internal sealed class RecordingAdminTransactionExecutor(
    AdminFileTestHarness owner,
    FakeTransactionExecutor inner) : ITransactionExecutor
{
    public int ExecutionCount { get; private set; }
    public int CommitCount => inner.CommitCount;
    public int RollbackCount => inner.RollbackCount;
    public List<IsolationLevel> IsolationLevels { get; } = [];

    public async Task<Result> ExecuteAsync(
        Func<CancellationToken, Task<Result>> operation,
        IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
        CancellationToken cancellationToken = default)
    {
        Begin(isolationLevel);
        var commits = inner.CommitCount;
        var rollbacks = inner.RollbackCount;
        try
        {
            var result = await inner.ExecuteAsync(operation, isolationLevel, cancellationToken);
            Finish(commits, rollbacks);
            return result;
        }
        catch
        {
            Finish(commits, rollbacks);
            throw;
        }
    }

    public async Task<Result<T>> ExecuteAsync<T>(
        Func<CancellationToken, Task<Result<T>>> operation,
        IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
        CancellationToken cancellationToken = default)
    {
        Begin(isolationLevel);
        var commits = inner.CommitCount;
        var rollbacks = inner.RollbackCount;
        try
        {
            var result = await inner.ExecuteAsync(operation, isolationLevel, cancellationToken);
            Finish(commits, rollbacks);
            return result;
        }
        catch
        {
            Finish(commits, rollbacks);
            throw;
        }
    }

    private void Begin(IsolationLevel isolationLevel)
    {
        ExecutionCount++;
        IsolationLevels.Add(isolationLevel);
        owner.Record("transaction.begin");
    }

    private void Finish(int previousCommits, int previousRollbacks)
    {
        if (inner.CommitCount > previousCommits)
        {
            owner.Record("transaction.commit");
        }
        else if (inner.RollbackCount > previousRollbacks)
        {
            owner.Record("transaction.rollback");
        }
    }
}
