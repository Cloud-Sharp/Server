using System.Data;
using System.Text.Json;
using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Observability;
using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Abstractions.Persistence.FileAnalyses;
using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Persistence.Tags;
using CloudSharp.Core.Abstractions.Processing;
using CloudSharp.Core.Abstractions.Storage;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Domain.Common.Event;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.Domain.FileAnalyses.Event;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.Domain.Files.Event;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.Domain.Tags;
using CloudSharp.Core.Domain.Tags.Event;
using CloudSharp.Core.UseCases;
using CloudSharp.Core.UseCases.FileAnalyses;
using CloudSharp.Core.UseCases.FileAnalyses.AdminListings;
using CloudSharp.Core.UseCases.FileAnalyses.AdminRetries;
using CloudSharp.Core.UseCases.FileAnalyses.Dtos;
using CloudSharp.Core.UseCases.FileAnalyses.Execution;
using CloudSharp.Core.UseCases.FileAnalyses.FailedListings;
using CloudSharp.Core.UseCases.FileAnalyses.MalwareScanCancellations;
using CloudSharp.Core.UseCases.FileAnalyses.Planning;
using CloudSharp.Core.Tests.UseCases.Workers;
using CloudSharp.Core.UseCases.FileAnalyses.Recoveries;
using CloudSharp.Core.UseCases.FileAnalyses.Retries;
using CloudSharp.TestSupport.Fakes;
using FluentResults;
using NUnit.Framework;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using ContentFile = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Core.Tests.UseCases.FileAnalyses;

internal sealed record RecordedAnalysisAdd(FileAnalysis Analysis, int TransactionId);
internal sealed record RecordedAnalysisUpdate(
    FileAnalysis Analysis,
    FileAnalysisStatus ExpectedStatus,
    Guid? ExpectedJobId,
    int TransactionId);
internal sealed record RecordedFileUpdate(ContentFile File, long ExpectedVersion, int TransactionId);
internal sealed record RecordedPlannedEvent(
    Guid AnalysisPublicId,
    FileAnalysisType AnalysisType,
    DateTimeOffset AvailableAt,
    int TransactionId);
internal sealed record RecordedOutcomeEvent(
    Guid AnalysisPublicId,
    FileAnalysisType AnalysisType,
    FileAnalysisStatus Status,
    string? ErrorCode,
    int TransactionId);
internal sealed record RecordedScanEvent(Guid FilePublicId, FileScanStatus Status, int TransactionId);
internal sealed record RecordedTagEvent(Guid FilePublicId, int TransactionId);
internal sealed record RecordedAudit(FileAnalysisRetryAudit Audit, int TransactionId);
internal sealed record RecordedDetection(FileMalwareDetectionAudit Audit, int TransactionId);
internal sealed record RecordedAuditAlert(
    FileAnalysisAuditKind Kind,
    Guid FilePublicId,
    Guid AnalysisPublicId,
    string Cause);
internal sealed record RecordedTagAdd(FileTag Link, int TransactionId);
internal sealed record RecordedTagCreate(Tag Tag, int TransactionId);
internal sealed record RecordedTagUpdate(Tag Tag, long ExpectedVersion, int TransactionId);
internal sealed record RecordedTagCreatedEvent(Guid TagPublicId, int TransactionId);
internal sealed record RecordedAutoTagRead(AutoTagLookup Lookup, long SpaceId, string Value, int TransactionId);
internal sealed record RecordedPointerAdvance(FileAnalysis Analysis, int TransactionId);

/// <summary>자동 태그가 Tag를 찾는 방식이다. 키 조회는 상태와 관계없이, 이름 조회는 ACTIVE Tag만 찾는다.</summary>
internal enum AutoTagLookup
{
    Key,
    ActiveName,
}

internal sealed record RecordedSave(
    int Number,
    int TransactionId,
    int AnalysisAdds,
    int AnalysisUpdates,
    int FileUpdates,
    int PlannedEvents,
    int OutcomeEvents,
    int ScanEvents,
    int TagEvents,
    int TagAdds,
    int Audits,
    int Detections,
    int TagCreates,
    int TagUpdates,
    int TagCreatedEvents);

internal sealed class FileAnalysisTestHarness
    : IAdminFileReader,
      IFileAccessReader,
      IFileAnalysisReader,
      IFileAnalysisWriter,
      IFileAnalysisResultPointerWriter,
      IFailedFileAnalysisReader,
      IFileAnalysisAuditWriter,
      IFileAnalysisAuditAlerts,
      IContentTreeLock,
      IFileAnalysisMaintenanceReader,
      IEventCollector,
      IFileAnalysisAutoTagReader,
      IMalwareScanner,
      IMetadataExtractor,
      IThumbnailGenerator,
      IFileAnalysisPreviewKindSelector,
      IFileAnalysisAutoTagColorSelector,
      IScanPendingFileReader,
      IMalwareScanPolicyReader,
      IFileWriter,
      ITagWriter,
      IFileTagReader,
      IFileTagWriter
{
    private readonly Dictionary<Guid, FileAnalysis> _analyses = [];
    private readonly Dictionary<Guid, Queue<FileAnalysis?>> _analysisReadScripts = [];
    private readonly Dictionary<long, Queue<FileAnalysis?>> _analysisIdReadScripts = [];
    private readonly Dictionary<(long FileId, FileAnalysisType Type), Queue<FileAnalysis?>> _latestReadScripts = [];
    private readonly Dictionary<long, Queue<IReadOnlySet<FileAnalysisType>>> _existingTypesScripts = [];
    private readonly Dictionary<long, FileAccessReadSnapshot> _files = [];
    private readonly Dictionary<long, Queue<FileAccessReadSnapshot?>> _fileReadScripts = [];
    private readonly Queue<Tag?> _keyedAutoTagReadScripts = new();
    private readonly Dictionary<long, Queue<IReadOnlyList<FileTag>>> _fileTagReadScripts = [];
    private readonly Queue<Result<FileMetadataReadSnapshot?>> _appliedMetadataScripts = new();

    public FileAnalysisTestHarness()
    {
        Transaction = new RecordingFileAnalysisTransaction(this);
        UnitOfWork = new RecordingFileAnalysisUnitOfWork(this, Transaction);
    }

    public RecordingFileAnalysisTransaction Transaction { get; }
    public RecordingFileAnalysisUnitOfWork UnitOfWork { get; }
    public FakeClock Clock { get; } = new(FileAnalysisTestData.Now);
    public FileAnalysisWorkerSettings Settings { get; set; } = FileAnalysisTestData.Settings();
    public RecordingDeliveries Deliveries { get; } = new();

    public List<string> Calls { get; } = [];
    public List<string> CommittedCalls { get; } = [];
    public List<string> RolledBackCalls { get; } = [];
    public List<RecordedAnalysisAdd> AnalysisAdds { get; } = [];
    public List<RecordedAnalysisUpdate> AnalysisUpdates { get; } = [];
    public List<RecordedFileUpdate> FileUpdates { get; } = [];
    public List<RecordedPlannedEvent> PlannedEvents { get; } = [];
    public List<RecordedOutcomeEvent> OutcomeEvents { get; } = [];
    public List<RecordedScanEvent> ScanEvents { get; } = [];
    public List<RecordedTagEvent> TagEvents { get; } = [];
    public List<RecordedTagAdd> TagAdds { get; } = [];
    public List<RecordedTagCreate> TagCreates { get; } = [];
    public List<RecordedTagUpdate> TagUpdates { get; } = [];
    public List<RecordedTagCreatedEvent> TagCreatedEvents { get; } = [];

    /// <summary>저장에 성공한 새 Tag다. 저장소처럼 내부 ID를 받은 snapshot으로 남는다.</summary>
    public List<RecordedTagCreate> SavedTags { get; } = [];
    public List<RecordedAudit> Audits { get; } = [];
    public List<RecordedDetection> Detections { get; } = [];
    public List<RecordedAuditAlert> AuditAlerts { get; } = [];
    public List<RecordedAuditAlert> UnconfirmedCommits { get; } = [];
    public List<(long MountId, ContentTreeLockMode Mode)> TreeLocks { get; } = [];
    public List<long> AppliedMetadataReads { get; } = [];
    public List<RecordedPointerAdvance> PointerAdvances { get; } = [];
    public List<RecordedSave> Saves { get; } = [];
    public List<Guid> AdminFileReads { get; } = [];
    public List<(long MountId, Guid FilePublicId)> ScopedFileReads { get; } = [];
    public List<long> FileReads { get; } = [];
    public List<(long? MountId, Guid AnalysisPublicId)> AnalysisReads { get; } = [];
    public List<long> AnalysisIdReads { get; } = [];
    public List<(long FileId, FileAnalysisType Type)> LatestReads { get; } = [];
    public List<long> ExistingTypesReads { get; } = [];
    public List<(long MountId, FileAnalysisType? Type, string? Cursor, int Limit)> MountPageReads { get; } = [];
    public List<(FileAnalysisType? Type, string? Cursor, int Limit)> AdminPageReads { get; } = [];
    public List<(DateTimeOffset InitialBefore, DateTimeOffset RetryBefore, int BatchSize)> PendingMaintenanceReads { get; } = [];
    public List<(FileAnalysisType Type, DateTimeOffset StartedBefore, int BatchSize)> TimedOutReads { get; } = [];
    public List<(DateTimeOffset CreatedAtOrAfter, DateTimeOffset CreatedBefore, int BatchSize)> UnplannedReads { get; } = [];
    public List<(DateTimeOffset Cutoff, int BatchSize)> ScanBatchReads { get; } = [];
    public List<(FileStorageReference Source, TimeSpan Timeout)> ScanCalls { get; } = [];
    public List<(FileStorageReference Source, TimeSpan Timeout)> MetadataCalls { get; } = [];
    public List<(FileStorageReference Source, Guid FilePublicId, Guid AnalysisPublicId, string PreviewKind, TimeSpan Timeout)> ThumbnailCalls { get; } = [];
    public List<string> DeletedAssetKeys { get; } = [];
    public List<MetadataExtractionResult> PreviewSelections { get; } = [];
    public List<RecordedAutoTagRead> AutoTagReads { get; } = [];
    public List<long> FileTagReads { get; } = [];
    public List<string> ColorSelections { get; } = [];

    public Queue<IError?> SaveOutcomes { get; } = new();
    public IError? AnalysisAddFailure { get; set; }
    public IError? AnalysisUpdateFailure { get; set; }
    public IError? FileUpdateFailure { get; set; }
    public Queue<IError?> FileUpdateOutcomes { get; } = new();
    public IError? TagAddFailure { get; set; }
    public IError? AuditFailure { get; set; }

    /// <summary>감사 등록이 Result 대신 던지는 예외다.</summary>
    public Exception? AuditException { get; set; }

    public IError? TreeLockFailure { get; set; }

    /// <summary>Mount 잠금이 읽는 행이다. 없는 Mount는 null이다.</summary>
    public ContentTreeMountSnapshot? LockedMount { get; set; } = new(SpaceId, MountStatus.Active);
    public IError? PointerFailure { get; set; }
    public IError? AnalysisReadFailure { get; set; }
    public IError? FileReadFailure { get; set; }
    public IError? MaintenanceFailure { get; set; }
    public IError? ScanBatchFailure { get; set; }
    public IError? AutoTagReadFailure { get; set; }
    public IError? ThumbnailDeleteFailure { get; set; }

    public Queue<Result<MalwareScanResult>> MalwareResults { get; } = new();
    public Queue<Result<MetadataExtractionResult>> MetadataResults { get; } = new();
    public Queue<Result<ThumbnailGenerationResult>> ThumbnailResults { get; } = new();
    public Queue<Result<FailedFileAnalysisReadPage>> MountPages { get; } = new();
    public Queue<Result<AdminFailedFileAnalysisReadPage>> AdminPages { get; } = new();
    public Queue<IReadOnlyList<ScanPendingFileReadSnapshot>> ScanBatches { get; } = new();
    public Queue<FileAnalysisResultPointerUpdate> PointerOutcomes { get; } = new();
    public MalwareScanPolicy ScanPolicy { get; set; } = FileAnalysisTestData.ScanPolicy();
    public IError? ScanPolicyFailure { get; set; }
    public int ScanPolicyReadCount { get; private set; }
    /// <summary>자동 태그 키 조회가 찾는 Tag다. 상태와 관계없이 키가 같으면 반환한다.</summary>
    public Tag? KeyedAutoTag { get; set; }

    /// <summary>비교 이름 조회가 찾는 Tag다. ACTIVE이고 비교 이름이 같을 때만 반환한다.</summary>
    public Tag? SameNameTag { get; set; }

    public List<FileTag> ExistingFileTags { get; } = [];
    public string AutoTagColor { get; set; } = "#4F9DDE";
    public long NextSavedTagId { get; set; } = 9_001;
    public string? PreviewKind { get; set; } = "IMAGE";
    public IReadOnlyList<FileAnalysis> PendingRecoveryCandidates { get; set; } = [];
    public IReadOnlyList<FileAnalysis> TimedOutRecoveryCandidates { get; set; } = [];
    public IReadOnlyList<Guid> UnplannedFilePublicIds { get; set; } = [];

    public PlanFileAnalysesUseCase Plan => new(
        this, this, this, this, this, this, UnitOfWork, Transaction, Clock, Settings);

    public ExecuteFileAnalysisUseCase Execute => new(
        this, this, this, this, this, this, this, this, this, this,
        this, this, this, this, this, this, UnitOfWork, Transaction, Clock, Settings);

    public RecoverFileAnalysesUseCase Recover => new(
        this, this, this, this, this, this, this, this, UnitOfWork, Transaction, Clock, Settings, Deliveries.Guard);

    public CancelPendingMalwareScansUseCase Cancel => new(
        this, this, this, this, UnitOfWork, Transaction, Clock, Settings);

    public ListFailedFileAnalysesUseCase ListFailed => new(this);
    public ListAdminFailedFileAnalysesUseCase ListAdminFailed => new(this);

    public RetryFileAnalysisUseCase Retry => new(
        this, this, this, this, this, this, this, this, UnitOfWork, Transaction, Clock, Settings);

    public RetryAdminFileAnalysisUseCase RetryAdmin => new(
        this, this, this, this, this, this, this, UnitOfWork, Transaction, Clock, Settings);

    public void Seed(
        FileAnalysis analysis,
        ContentFile? file = null,
        SpaceStatus spaceStatus = SpaceStatus.Active,
        MountStatus mountStatus = MountStatus.Active)
    {
        _analyses[analysis.PublicId] = FileAnalysisTestData.Copy(analysis);
        if (file is not null)
        {
            SeedFile(file, spaceStatus, mountStatus);
        }
    }

    public void SeedFile(
        ContentFile file,
        SpaceStatus spaceStatus = SpaceStatus.Active,
        MountStatus mountStatus = MountStatus.Active) =>
        _files[file.Id] = FileAnalysisTestData.Access(file, spaceStatus, mountStatus);

    public void ScriptAnalysisReads(params FileAnalysis?[] analyses)
    {
        var key = analyses.First(analysis => analysis is not null)!.PublicId;
        _analysisReadScripts[key] = new Queue<FileAnalysis?>(analyses);
    }

    public void ScriptAnalysisIdReads(long analysisId, params FileAnalysis?[] analyses) =>
        _analysisIdReadScripts[analysisId] = new Queue<FileAnalysis?>(analyses);

    public void ScriptLatestReads(long fileId, FileAnalysisType type, params FileAnalysis?[] analyses) =>
        _latestReadScripts[(fileId, type)] = new Queue<FileAnalysis?>(analyses);

    public void ScriptExistingTypes(long fileId, params IReadOnlySet<FileAnalysisType>[] values) =>
        _existingTypesScripts[fileId] = new Queue<IReadOnlySet<FileAnalysisType>>(values);

    public void ScriptFileReads(long fileId, params FileAccessReadSnapshot?[] files) =>
        _fileReadScripts[fileId] = new Queue<FileAccessReadSnapshot?>(files);

    /// <summary>
    /// 반영된 메타데이터 조회의 결과를 차례로 정한다. 다 쓰면 저장된 COMPLETED·PARTIAL METADATA 중 순서가 가장 큰 결과를
    /// 파일에 반영된 결과로 본다.
    /// </summary>
    public void ScriptAppliedMetadataReads(params Result<FileMetadataReadSnapshot?>[] results)
    {
        foreach (var result in results)
        {
            _appliedMetadataScripts.Enqueue(result);
        }
    }

    /// <summary>자동 태그 키 조회의 결과를 차례로 정한다. 다 쓰면 <see cref="KeyedAutoTag"/>로 돌아간다.</summary>
    public void ScriptKeyedAutoTagReads(params Tag?[] tags)
    {
        foreach (var tag in tags)
        {
            _keyedAutoTagReadScripts.Enqueue(tag);
        }
    }

    /// <summary>파일 연결 조회의 결과를 차례로 정한다. 다 쓰면 <see cref="ExistingFileTags"/>로 돌아간다.</summary>
    public void ScriptFileTagReads(long fileId, params IReadOnlyList<FileTag>[] reads) =>
        _fileTagReadScripts[fileId] = new Queue<IReadOnlyList<FileTag>>(reads);

    public void EnqueueScanBatch(params (FileAnalysis Analysis, ContentFile File)[] entries)
    {
        foreach (var (analysis, file) in entries)
        {
            Seed(analysis, file);
        }

        ScanBatches.Enqueue(entries.Select(entry =>
            new ScanPendingFileReadSnapshot(entry.Analysis.Id, FileAnalysisTestData.Copy(entry.File))).ToArray());
    }

    public void EnqueueScanBatch(IReadOnlyList<ScanPendingFileReadSnapshot> entries) => ScanBatches.Enqueue(entries);

    public void AssertNoDependencyCalls()
    {
        Assert.That(Calls, Is.Empty);
        Assert.That(Transaction.CommitCount, Is.Zero);
        Assert.That(Transaction.RollbackCount, Is.Zero);
    }

    public void AssertNoWrites()
    {
        Assert.That(AnalysisAdds, Is.Empty);
        Assert.That(AnalysisUpdates, Is.Empty);
        Assert.That(FileUpdates, Is.Empty);
        Assert.That(PlannedEvents, Is.Empty);
        Assert.That(OutcomeEvents, Is.Empty);
        Assert.That(ScanEvents, Is.Empty);
        Assert.That(TagEvents, Is.Empty);
        Assert.That(TagAdds, Is.Empty);
        Assert.That(TagCreates, Is.Empty);
        Assert.That(TagUpdates, Is.Empty);
        Assert.That(TagCreatedEvents, Is.Empty);
        Assert.That(Audits, Is.Empty);
        Assert.That(Detections, Is.Empty);
        Assert.That(PointerAdvances, Is.Empty);
        Assert.That(Saves, Is.Empty);
    }

    /// <summary>쓰기 트랜잭션을 한 번 열어 확인만 하고, 아무것도 등록하지 않은 채 롤백했다.</summary>
    public void AssertRejectedInTransaction()
    {
        AssertNoWrites();
        Assert.That(AuditAlerts, Is.Empty);
        Assert.That(Transaction.TransactionIds, Has.Count.EqualTo(1));
        Assert.That(Transaction.RollbackCount, Is.EqualTo(1));
        Assert.That(Transaction.CommitCount, Is.Zero);
    }

    public void AssertFailedOutcomeInTransaction(Guid analysisPublicId, string errorCode, int transactionId)
    {
        var outcome = OutcomeEvents.Single(item => item.AnalysisPublicId == analysisPublicId
            && item.TransactionId == transactionId);
        Assert.That(outcome.Status, Is.EqualTo(FileAnalysisStatus.Failed));
        Assert.That(outcome.ErrorCode, Is.EqualTo(errorCode));
        Assert.That(Transaction.CommittedTransactionIds, Does.Contain(transactionId));
    }

    internal void Record(string call)
    {
        Calls.Add(call);
        Transaction.Record(call);
    }

    internal void CommitWrites(int transactionId)
    {
        foreach (var add in AnalysisAdds.Where(item => item.TransactionId == transactionId))
        {
            _analyses[add.Analysis.PublicId] = FileAnalysisTestData.Copy(add.Analysis);
        }

        foreach (var update in AnalysisUpdates.Where(item => item.TransactionId == transactionId))
        {
            _analyses[update.Analysis.PublicId] = FileAnalysisTestData.Copy(update.Analysis);
        }

        foreach (var update in FileUpdates.Where(item => item.TransactionId == transactionId))
        {
            if (_files.TryGetValue(update.File.Id, out var current))
            {
                _files[update.File.Id] = current with { File = FileAnalysisTestData.Copy(update.File) };
            }
        }
    }

    public Task<Result<AdminFileReadSnapshot?>> FindByPublicIdAsync(
        Guid filePublicId,
        CancellationToken cancellationToken = default)
    {
        Record("file.read-unscoped");
        AdminFileReads.Add(filePublicId);
        if (FileReadFailure is { } failure)
        {
            return Task.FromResult(Result.Fail<AdminFileReadSnapshot?>(failure));
        }

        var file = _files.Values.Select(snapshot => snapshot.File).SingleOrDefault(item => item.PublicId == filePublicId);
        return Task.FromResult(Result.Ok(file is null
            ? null
            : new AdminFileReadSnapshot(
                FileAnalysisTestData.Copy(file), PublicId(file.SpaceId), PublicId(300_000 + file.MountId), null)));
    }

    public Task<Result<AdminFileReadPage>> ReadAsync(
        FileScanStatus scanStatus,
        bool? released,
        string? cursor,
        int limit,
        CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("FA-01 must use the unscoped PublicId lookup.");

    public Task<Result<FileAccessReadSnapshot?>> FindByPublicIdAsync(
        long mountId,
        Guid filePublicId,
        CancellationToken cancellationToken = default)
    {
        Record("file.read-scoped-public-id");
        ScopedFileReads.Add((mountId, filePublicId));
        var snapshot = _files.Values.SingleOrDefault(item => item.File.MountId == mountId && item.File.PublicId == filePublicId);
        return Task.FromResult(Result.Ok(Copy(snapshot)));
    }

    public Task<Result<FileAccessReadSnapshot?>> FindByIdForUpdateAsync(
        long fileId, CancellationToken cancellationToken = default)
    {
        Transaction.RequireActive();
        Record("file.lock-access");
        return FindByIdAsync(fileId, cancellationToken);
    }

    public Task<Result<FileAccessReadSnapshot?>> FindByIdAsync(
        long fileId,
        CancellationToken cancellationToken = default)
    {
        Record("file.read-access");
        FileReads.Add(fileId);
        if (FileReadFailure is { } failure)
        {
            return Task.FromResult(Result.Fail<FileAccessReadSnapshot?>(failure));
        }

        if (_fileReadScripts.TryGetValue(fileId, out var script) && script.Count > 0)
        {
            return Task.FromResult(Result.Ok(Copy(script.Dequeue())));
        }

        return Task.FromResult(Result.Ok(Copy(_files.GetValueOrDefault(fileId))));
    }

    public Task<Result<FileAnalysisReadSnapshot?>> ReadAsync(
        Guid analysisPublicId,
        CancellationToken cancellationToken = default) => ReadAnalysis(null, analysisPublicId);

    public Task<Result<FileAnalysisReadSnapshot?>> ReadAsync(
        long mountId,
        Guid analysisPublicId,
        CancellationToken cancellationToken = default) => ReadAnalysis(mountId, analysisPublicId);

    private Task<Result<FileAnalysisReadSnapshot?>> ReadAnalysis(long? mountId, Guid publicId)
    {
        Record(mountId.HasValue ? "analysis.read-scoped" : "analysis.read");
        AnalysisReads.Add((mountId, publicId));
        if (AnalysisReadFailure is { } failure)
        {
            return Task.FromResult(Result.Fail<FileAnalysisReadSnapshot?>(failure));
        }

        FileAnalysis? analysis;
        if (_analysisReadScripts.TryGetValue(publicId, out var script) && script.Count > 0)
        {
            analysis = script.Dequeue();
        }
        else
        {
            _analyses.TryGetValue(publicId, out analysis);
        }

        if (analysis is null || mountId.HasValue && analysis.MountId != mountId.Value)
        {
            return Task.FromResult(Result.Ok<FileAnalysisReadSnapshot?>(null));
        }

        return Task.FromResult(Result.Ok<FileAnalysisReadSnapshot?>(new(
            FileAnalysisTestData.Copy(analysis), PublicId(analysis.SpaceId), PublicId(300_000 + analysis.MountId))));
    }

    Task<Result<FileAnalysis?>> IFileAnalysisReader.FindByIdAsync(
        long analysisId,
        CancellationToken cancellationToken)
    {
        Record("analysis.read-id");
        AnalysisIdReads.Add(analysisId);
        if (_analysisIdReadScripts.TryGetValue(analysisId, out var script) && script.Count > 0)
        {
            return Task.FromResult(Result.Ok(Copy(script.Dequeue())));
        }

        return Task.FromResult(Result.Ok(Copy(_analyses.Values.SingleOrDefault(item => item.Id == analysisId))));
    }

    public Task<Result<FileAnalysis?>> FindLatestAsync(
        long fileId,
        FileAnalysisType analysisType,
        CancellationToken cancellationToken = default)
    {
        Record("analysis.read-latest");
        LatestReads.Add((fileId, analysisType));
        if (_latestReadScripts.TryGetValue((fileId, analysisType), out var script) && script.Count > 0)
        {
            return Task.FromResult(Result.Ok(Copy(script.Dequeue())));
        }

        var latest = _analyses.Values
            .Where(item => item.FileId == fileId && item.AnalysisType == analysisType)
            .MaxBy(item => item.ExecutionSequence);
        return Task.FromResult(Result.Ok(Copy(latest)));
    }

    public Task<Result<IReadOnlySet<FileAnalysisType>>> ReadExistingTypesAsync(
        long fileId,
        CancellationToken cancellationToken = default)
    {
        Record("analysis.read-existing-types");
        ExistingTypesReads.Add(fileId);
        if (_existingTypesScripts.TryGetValue(fileId, out var script) && script.Count > 0)
        {
            return Task.FromResult(Result.Ok(script.Dequeue()));
        }

        IReadOnlySet<FileAnalysisType> types = _analyses.Values
            .Where(item => item.FileId == fileId)
            .Select(item => item.AnalysisType)
            .ToHashSet();
        return Task.FromResult(Result.Ok(types));
    }

    public Task<Result<FileMetadataReadSnapshot?>> ReadAppliedMetadataAsync(
        long fileId,
        CancellationToken cancellationToken = default)
    {
        Record("analysis.read-applied-metadata");
        AppliedMetadataReads.Add(fileId);
        if (_appliedMetadataScripts.Count > 0)
        {
            return Task.FromResult(_appliedMetadataScripts.Dequeue());
        }

        var applied = _analyses.Values
            .Where(item => item.FileId == fileId && item.AnalysisType == FileAnalysisType.Metadata
                && item.Status is FileAnalysisStatus.Completed or FileAnalysisStatus.Partial)
            .MaxBy(item => item.ExecutionSequence);
        if (applied is null)
        {
            return Task.FromResult(Result.Ok<FileMetadataReadSnapshot?>(null));
        }

        using var document = JsonDocument.Parse(applied.ResultJson!);
        return Task.FromResult(Result.Ok<FileMetadataReadSnapshot?>(new(
            document.RootElement.TryGetProperty("previewKind", out var kind) ? kind.GetString() : null)));
    }

    public Task<Result<ContentTreeMountSnapshot?>> AcquireAsync(
        long mountId,
        ContentTreeLockMode mode,
        CancellationToken cancellationToken = default)
    {
        Transaction.RequireActive();
        Record("mount.lock");
        TreeLocks.Add((mountId, mode));
        return Task.FromResult(TreeLockFailure is { } failure
            ? Result.Fail<ContentTreeMountSnapshot?>(failure)
            : Result.Ok(LockedMount));
    }

    public Task<Result> AddAsync(FileAnalysis analysis, CancellationToken cancellationToken = default)
    {
        var transactionId = Transaction.RequireActive();
        Record("analysis.add");
        AnalysisAdds.Add(new(FileAnalysisTestData.Copy(analysis), transactionId));
        if (AnalysisAddFailure is null)
        {
            foreach (var planned in analysis.DomainEvents.OfType<FileAnalysisPlanned>())
            {
                Record("analysis.event-planned");
                PlannedEvents.Add(new(planned.FileAnalysisPublicId, planned.AnalysisType, planned.AvailableAt, transactionId));
            }
        }
        return Task.FromResult(AnalysisAddFailure is { } failure ? Result.Fail(failure) : Result.Ok());
    }

    public Task<Result> UpdateAsync(
        FileAnalysis analysis,
        FileAnalysisStatus expectedStatus,
        Guid? expectedJobId,
        CancellationToken cancellationToken = default)
    {
        var transactionId = Transaction.RequireActive();
        Record("analysis.update");
        AnalysisUpdates.Add(new(
            FileAnalysisTestData.Copy(analysis), expectedStatus, expectedJobId, transactionId));
        if (AnalysisUpdateFailure is null)
        {
            foreach (var outcome in analysis.DomainEvents.Where(e =>
                e is FileAnalysisCompleted or FileAnalysisPartiallyCompleted or FileAnalysisFailed))
            {
                Record("analysis.event-outcome");
                OutcomeEvents.Add(new(analysis.PublicId, analysis.AnalysisType, analysis.Status, analysis.ErrorCode, transactionId));
            }
        }
        return Task.FromResult(AnalysisUpdateFailure is { } failure ? Result.Fail(failure) : Result.Ok());
    }

    public Task<Result<FileAnalysisResultPointerUpdate>> TryAdvanceAsync(
        FileAnalysis analysis,
        CancellationToken cancellationToken = default)
    {
        var transactionId = Transaction.RequireActive();
        Record("analysis.advance-pointer");
        PointerAdvances.Add(new(FileAnalysisTestData.Copy(analysis), transactionId));
        if (PointerFailure is { } failure)
        {
            return Task.FromResult(Result.Fail<FileAnalysisResultPointerUpdate>(failure));
        }

        return Task.FromResult(Result.Ok(PointerOutcomes.Count > 0
            ? PointerOutcomes.Dequeue()
            : new FileAnalysisResultPointerUpdate(true, true)));
    }

    public Task<Result<FailedFileAnalysisReadPage>> ReadMountPageAsync(
        long mountId,
        FileAnalysisType? analysisType,
        string? cursor,
        int limit,
        CancellationToken cancellationToken = default)
    {
        Record("failed-list.read-mount");
        MountPageReads.Add((mountId, analysisType, cursor, limit));
        return Task.FromResult(MountPages.Count > 0
            ? MountPages.Dequeue()
            : Result.Ok(new FailedFileAnalysisReadPage([], null)));
    }

    public Task<Result<AdminFailedFileAnalysisReadPage>> ReadAdminPageAsync(
        FileAnalysisType? analysisType,
        string? cursor,
        int limit,
        CancellationToken cancellationToken = default)
    {
        Record("failed-list.read-admin");
        AdminPageReads.Add((analysisType, cursor, limit));
        return Task.FromResult(AdminPages.Count > 0
            ? AdminPages.Dequeue()
            : Result.Ok(new AdminFailedFileAnalysisReadPage([], null)));
    }

    public void EnqueueMountPageFailure(string errorCode) =>
        MountPages.Enqueue(Result.Fail<FailedFileAnalysisReadPage>(FileAnalysisTestData.Error(errorCode)));

    public void EnqueueAdminPageFailure(string errorCode) =>
        AdminPages.Enqueue(Result.Fail<AdminFailedFileAnalysisReadPage>(FileAnalysisTestData.Error(errorCode)));

    public Task<Result> RecordRetryAsync(
        FileAnalysisRetryAudit audit,
        CancellationToken cancellationToken = default)
    {
        var transactionId = Transaction.RequireActive();
        Record("analysis.audit");
        Audits.Add(new(audit, transactionId));
        return FinishAudit();
    }

    public Task<Result> RecordMalwareDetectionAsync(
        FileMalwareDetectionAudit audit,
        CancellationToken cancellationToken = default)
    {
        var transactionId = Transaction.RequireActive();
        Record("analysis.audit-detection");
        Detections.Add(new(audit, transactionId));
        return FinishAudit();
    }

    private Task<Result> FinishAudit() => AuditException is { } exception
        ? throw exception
        : Task.FromResult(AuditFailure is { } failure ? Result.Fail(failure) : Result.Ok());

    void IFileAnalysisAuditAlerts.Failed(
        FileAnalysisAuditKind kind, Guid filePublicId, Guid analysisPublicId, string cause)
    {
        // 외부로 나가는 경보는 되돌릴 수 없으므로 트랜잭션 밖에서만 보낸다.
        Transaction.RequireInactive();
        Record("alert.audit-failed");
        AuditAlerts.Add(new(kind, filePublicId, analysisPublicId, cause));
    }

    void IFileAnalysisAuditAlerts.CommitUnconfirmed(
        FileAnalysisAuditKind kind, Guid filePublicId, Guid analysisPublicId, string cause)
    {
        Transaction.RequireInactive();
        UnconfirmedCommits.Add(new(kind, filePublicId, analysisPublicId, cause));
    }

    public Task<Result<FileAnalysis?>> ReadAnalysisForUpdateAsync(
        Guid analysisPublicId, CancellationToken cancellationToken = default)
    {
        Record("analysis.lock");
        var row = PendingRecoveryCandidates.Concat(TimedOutRecoveryCandidates)
            .SingleOrDefault(x => x.PublicId == analysisPublicId);
        return Task.FromResult(Result.Ok(Copy(row)));
    }

    public Task<Result<Guid?>> ReadUnplannedFileForUpdateAsync(
        Guid filePublicId, CancellationToken cancellationToken = default)
    {
        Record("file.lock");
        return Task.FromResult(Result.Ok<Guid?>(UnplannedFilePublicIds.Contains(filePublicId) ? filePublicId : null));
    }

    public Task<Result<IReadOnlyList<FileAnalysis>>> ReadPendingForRedeliveryAsync(
        DateTimeOffset initialCreatedBefore,
        DateTimeOffset retryCreatedBefore,
        int batchSize,
        Guid? afterPublicId = null,
        CancellationToken cancellationToken = default)
    {
        Record("maintenance.read-pending");
        PendingMaintenanceReads.Add((initialCreatedBefore, retryCreatedBefore, batchSize));
        if (MaintenanceFailure is { } failure)
        {
            return Task.FromResult(Result.Fail<IReadOnlyList<FileAnalysis>>(failure));
        }

        return Task.FromResult(Result.Ok<IReadOnlyList<FileAnalysis>>(
            PendingRecoveryCandidates.Where(x => x.PublicId.CompareTo(afterPublicId ?? Guid.Empty) > 0)
                .OrderBy(x => x.PublicId).Take(batchSize).Select(FileAnalysisTestData.Copy).ToArray()));
    }

    public Task<Result<IReadOnlyList<FileAnalysis>>> ReadTimedOutAsync(
        FileAnalysisType analysisType,
        DateTimeOffset startedBefore,
        int batchSize,
        Guid? afterPublicId = null,
        CancellationToken cancellationToken = default)
    {
        Record($"maintenance.read-timed-out:{analysisType}");
        TimedOutReads.Add((analysisType, startedBefore, batchSize));
        if (MaintenanceFailure is { } failure)
        {
            return Task.FromResult(Result.Fail<IReadOnlyList<FileAnalysis>>(failure));
        }

        return Task.FromResult(Result.Ok<IReadOnlyList<FileAnalysis>>(TimedOutRecoveryCandidates
            .Where(item => item.AnalysisType == analysisType && item.PublicId.CompareTo(afterPublicId ?? Guid.Empty) > 0)
            .OrderBy(item => item.PublicId).Take(batchSize)
            .Select(FileAnalysisTestData.Copy)
            .ToArray()));
    }

    public Task<Result<IReadOnlyList<Guid>>> ReadUnplannedFilePublicIdsAsync(
        DateTimeOffset createdAtOrAfter,
        DateTimeOffset createdBefore,
        int batchSize,
        Guid? afterPublicId = null,
        CancellationToken cancellationToken = default)
    {
        Record("maintenance.read-unplanned");
        UnplannedReads.Add((createdAtOrAfter, createdBefore, batchSize));
        if (MaintenanceFailure is { } failure)
        {
            return Task.FromResult(Result.Fail<IReadOnlyList<Guid>>(failure));
        }

        return Task.FromResult(Result.Ok<IReadOnlyList<Guid>>(UnplannedFilePublicIds
            .Where(x => x.CompareTo(afterPublicId ?? Guid.Empty) > 0).Order().Take(batchSize).ToArray()));
    }

    public void Add(IDomainEvent domainEvent)
    {
        var transactionId = Transaction.RequireActive();
        var planned = (FileAnalysisPlanned)domainEvent;
        Record("analysis.event-planned");
        PlannedEvents.Add(new(planned.FileAnalysisPublicId, planned.AnalysisType, planned.AvailableAt, transactionId));
    }

    public Task<Result<Tag?>> FindByKeyForShareAsync(
        long spaceId,
        string autoTagKey,
        CancellationToken cancellationToken = default)
    {
        var transactionId = Transaction.RequireActive();
        Record("auto-tag.read-key");
        AutoTagReads.Add(new(AutoTagLookup.Key, spaceId, autoTagKey, transactionId));
        if (AutoTagReadFailure is { } failure)
        {
            return Task.FromResult(Result.Fail<Tag?>(failure));
        }

        // 같은 트랜잭션에서 저장한 새 Tag는 저장소처럼 내부 ID와 함께 다시 읽힌다.
        var tag = SavedTags.LastOrDefault(item => item.TransactionId == transactionId
                && item.Tag.SpaceId == spaceId && item.Tag.AutoTagKey == autoTagKey)?.Tag;
        if (tag is null && _keyedAutoTagReadScripts.Count > 0)
        {
            tag = _keyedAutoTagReadScripts.Dequeue();
        }
        else if (tag is null)
        {
            tag = KeyedAutoTag is { } keyed && keyed.SpaceId == spaceId && keyed.AutoTagKey == autoTagKey
                ? keyed
                : null;
        }

        return Task.FromResult(Result.Ok(tag is null ? null : FileAnalysisTestData.Copy(tag)));
    }

    public Task<Result<Tag?>> FindActiveByNameForUpdateAsync(
        long spaceId,
        string normalizedName,
        CancellationToken cancellationToken = default)
    {
        var transactionId = Transaction.RequireActive();
        Record("auto-tag.read-name");
        AutoTagReads.Add(new(AutoTagLookup.ActiveName, spaceId, normalizedName, transactionId));
        if (AutoTagReadFailure is { } failure)
        {
            return Task.FromResult(Result.Fail<Tag?>(failure));
        }

        var tag = SameNameTag is { } candidate && candidate.SpaceId == spaceId
            && candidate.NormalizedName == normalizedName && candidate.Status == TagStatus.Active
                ? FileAnalysisTestData.Copy(candidate)
                : null;
        return Task.FromResult(Result.Ok(tag));
    }

    public Task<Result> AddAsync(Tag tag, CancellationToken cancellationToken = default)
    {
        var transactionId = Transaction.RequireActive();
        Record("tag.add");
        TagCreates.Add(new(FileAnalysisTestData.Copy(tag), transactionId));
        foreach (var created in tag.DomainEvents.OfType<TagCreated>())
        {
            Record("tag.event-created");
            TagCreatedEvents.Add(new(created.TagPublicId, transactionId));
        }
        return Task.FromResult(Result.Ok());
    }

    public Task<Result> UpdateAsync(Tag tag, long expectedVersion, CancellationToken cancellationToken = default)
    {
        var transactionId = Transaction.RequireActive();
        Record("tag.update");
        TagUpdates.Add(new(FileAnalysisTestData.Copy(tag), expectedVersion, transactionId));
        return Task.FromResult(Result.Ok());
    }

    public Task<Result<IReadOnlyList<FileTag>>> ReadActiveAsync(
        long fileId,
        CancellationToken cancellationToken = default)
    {
        Record("file-tag.read");
        FileTagReads.Add(fileId);
        IReadOnlyList<FileTag> links = _fileTagReadScripts.TryGetValue(fileId, out var script) && script.Count > 0
            ? script.Dequeue()
            : ExistingFileTags.Where(link => link.FileId == fileId).ToArray();
        return Task.FromResult(Result.Ok<IReadOnlyList<FileTag>>(links.Select(Copy).ToArray()));
    }

    public string Select(string magikaGroup)
    {
        Record("auto-tag.select-color");
        ColorSelections.Add(magikaGroup);
        return AutoTagColor;
    }

    /// <summary>저장에 성공하면 그 트랜잭션에서 등록한 새 Tag에 저장소처럼 내부 ID를 준다.</summary>
    internal void AssignSavedTagIds(int transactionId)
    {
        foreach (var create in TagCreates.Where(item => item.TransactionId == transactionId))
        {
            if (SavedTags.Any(saved => saved.Tag.PublicId == create.Tag.PublicId))
            {
                continue;
            }

            var tag = create.Tag;
            SavedTags.Add(new(Tag.Reconstitute(
                NextSavedTagId++, tag.PublicId, tag.SpaceId, tag.CreatedByUserId, tag.AutoTagKey, tag.Name,
                tag.NormalizedName, tag.Color, tag.Status, tag.Version, tag.CreatedAt, tag.UpdatedAt, tag.DeletedAt),
                transactionId));
        }
    }

    public Task<Result<MalwareScanResult>> ScanAsync(
        FileStorageReference source,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        Transaction.RequireInactive();
        Record("processor.scan");
        ScanCalls.Add((source, timeout));
        return Task.FromResult(MalwareResults.Count > 0
            ? MalwareResults.Dequeue()
            : Result.Ok(new MalwareScanResult(MalwareScanVerdict.Passed)));
    }

    public Task<Result<MetadataExtractionResult>> ExtractAsync(
        FileStorageReference source,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        Transaction.RequireInactive();
        Record("processor.metadata");
        MetadataCalls.Add((source, timeout));
        return Task.FromResult(MetadataResults.Count > 0
            ? MetadataResults.Dequeue()
            : Result.Ok(new MetadataExtractionResult("image", "png", "image/png", 0.99)));
    }

    public Task<Result<ThumbnailGenerationResult>> GenerateAsync(
        FileStorageReference source,
        Guid filePublicId,
        Guid analysisPublicId,
        string previewKind,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        Transaction.RequireInactive();
        Record("processor.thumbnail");
        ThumbnailCalls.Add((source, filePublicId, analysisPublicId, previewKind, timeout));
        return Task.FromResult(ThumbnailResults.Count > 0
            ? ThumbnailResults.Dequeue()
            : Result.Ok(new ThumbnailGenerationResult("derived/current.webp", "image/webp", 320, 200, 1_024)));
    }

    public Task<Result> DeleteAsync(string storageObjectKey, CancellationToken cancellationToken = default)
    {
        Transaction.RequireInactive();
        Record("processor.thumbnail-delete");
        DeletedAssetKeys.Add(storageObjectKey);
        return Task.FromResult(ThumbnailDeleteFailure is { } failure ? Result.Fail(failure) : Result.Ok());
    }

    public string? Select(MetadataExtractionResult metadata)
    {
        Record("preview.select");
        PreviewSelections.Add(metadata);
        return PreviewKind;
    }

    public Task<Result<IReadOnlyList<ScanPendingFileReadSnapshot>>> ReadAsync(
        DateTimeOffset cutoff,
        int batchSize,
        CancellationToken cancellationToken = default)
    {
        Record("scan-cancel.read-batch");
        ScanBatchReads.Add((cutoff, batchSize));
        if (ScanBatchFailure is { } failure)
        {
            return Task.FromResult(Result.Fail<IReadOnlyList<ScanPendingFileReadSnapshot>>(failure));
        }

        return Task.FromResult(Result.Ok(ScanBatches.Count > 0
            ? ScanBatches.Dequeue()
            : (IReadOnlyList<ScanPendingFileReadSnapshot>)[]));
    }

    public Task<Result<MalwareScanPolicy>> ReadAsync(CancellationToken cancellationToken = default)
    {
        Record("scan-policy.read");
        ScanPolicyReadCount++;
        return Task.FromResult(ScanPolicyFailure is { } failure
            ? Result.Fail<MalwareScanPolicy>(failure)
            : Result.Ok(ScanPolicy));
    }

    public Task<Result> UpdateAsync(
        ContentFile file,
        long expectedVersion,
        CancellationToken cancellationToken = default)
    {
        var transactionId = Transaction.RequireActive();
        Record("file.update");
        FileUpdates.Add(new(FileAnalysisTestData.Copy(file), expectedVersion, transactionId));
        var failure = FileUpdateOutcomes.Count > 0 ? FileUpdateOutcomes.Dequeue() : FileUpdateFailure;
        if (failure is null)
        {
            foreach (var change in file.DomainEvents)
            {
                switch (change)
                {
                    case FileTagsChanged tags:
                        Record("file.event-tags-changed");
                        TagEvents.Add(new(tags.FilePublicId, transactionId));
                        break;
                    case FileScanPassed or FileScanFailed or FileMalwareDetected:
                        Record("file.event-scan");
                        ScanEvents.Add(new(file.PublicId, file.ScanStatus, transactionId));
                        break;
                }
            }
        }
        return Task.FromResult(failure is null ? Result.Ok() : Result.Fail(failure));
    }

    public Task<Result> AddAsync(FileTag link, CancellationToken cancellationToken = default)
    {
        var transactionId = Transaction.RequireActive();
        Record("file-tag.add");
        TagAdds.Add(new(Copy(link), transactionId));
        return Task.FromResult(TagAddFailure is { } failure ? Result.Fail(failure) : Result.Ok());
    }

    public Task<Result> UpdateAsync(FileTag link, CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("Automatic tagging only attaches links.");

    public Task<Result> RemoveByTagAsync(
        long tagId,
        DateTimeOffset deletedAt,
        CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("Automatic tagging does not remove links.");

    public Task<Result> MergeByTagAsync(
        long sourceTagId,
        long targetTagId,
        DateTimeOffset deletedAt,
        CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("Automatic tagging does not merge links.");

    private static FileAnalysis? Copy(FileAnalysis? analysis) =>
        analysis is null ? null : FileAnalysisTestData.Copy(analysis);

    private static FileAccessReadSnapshot? Copy(FileAccessReadSnapshot? snapshot) =>
        snapshot is null ? null : snapshot with { File = FileAnalysisTestData.Copy(snapshot.File) };

    private static FileTag Copy(FileTag link) =>
        FileTag.Reconstitute(
            link.Id, link.SpaceId, link.MountId, link.FileId, link.TagId, link.CreatedByUserId,
            link.CreatedAt, link.DeletedAt);
}

internal enum TransactionFault
{
    BeginUnavailable,
    RollbackAndReplay,
    CommitResponseLost,
    ThrowAfterCommit,
}

internal sealed class RecordingFileAnalysisTransaction(FileAnalysisTestHarness owner) : ITransactionExecutor
{
    private sealed record TransactionState(int Id, List<string> Calls);

    private TransactionState? _current;
    private int _nextTransactionId;
    public (int TransactionId, TransactionFault Fault)? FaultAt { get; set; }

    public int CommitCount { get; private set; }
    public int RollbackCount { get; private set; }
    public List<int> CommittedTransactionIds { get; } = [];
    public List<int> RolledBackTransactionIds { get; } = [];
    public List<int> TransactionIds { get; } = [];

    public int RequireActive() => _current?.Id
        ?? throw new InvalidOperationException("The write requires an active transaction.");

    public void RequireInactive()
    {
        if (_current is not null)
        {
            throw new InvalidOperationException("Processing and asset deletion require no active transaction.");
        }
    }

    public void Record(string call) => _current?.Calls.Add(call);

    public async Task<Result> ExecuteAsync(
        Func<CancellationToken, Task<Result>> operation,
        IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
        CancellationToken cancellationToken = default)
    {
        var state = Begin();
        try
        {
            var result = await operation(cancellationToken);
            Finish(state, result.IsSuccess);
            return result;
        }
        catch
        {
            Rollback(state);
            throw;
        }
    }

    public async Task<Result<T>> ExecuteAsync<T>(
        Func<CancellationToken, Task<Result<T>>> operation,
        IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
        CancellationToken cancellationToken = default)
    {
        TransactionFault? fault = FaultAt is { } target && target.TransactionId == _nextTransactionId + 1
            ? target.Fault : null;
        if (fault == TransactionFault.BeginUnavailable)
        {
            return Result.Fail<T>(CommonError.DependencyUnavailable());
        }

        var state = Begin();
        try
        {
            var result = await operation(cancellationToken);
            if (result.IsSuccess && fault == TransactionFault.RollbackAndReplay)
            {
                Rollback(state);
                return await ExecuteAsync(operation, isolationLevel, cancellationToken);
            }

            Finish(state, result.IsSuccess);
            if (result.IsFailed)
            {
                return result;
            }

            return fault switch
            {
                TransactionFault.CommitResponseLost => Result.Fail<T>(CommonError.DependencyUnavailable()),
                TransactionFault.ThrowAfterCommit => throw new TimeoutException(),
                _ => result,
            };
        }
        catch
        {
            Rollback(state);
            throw;
        }
    }

    private TransactionState Begin()
    {
        RequireInactive();
        var state = new TransactionState(++_nextTransactionId, []);
        _current = state;
        TransactionIds.Add(state.Id);
        owner.Record("transaction.begin");
        return state;
    }

    private void Finish(TransactionState state, bool success)
    {
        if (ReferenceEquals(_current, state) is false)
        {
            throw new InvalidOperationException("The transaction completed out of order.");
        }

        if (success)
        {
            owner.Record("transaction.commit");
            CommitCount++;
            CommittedTransactionIds.Add(state.Id);
            owner.CommittedCalls.AddRange(state.Calls);
            owner.CommitWrites(state.Id);
            _current = null;
            return;
        }

        Rollback(state);
    }

    private void Rollback(TransactionState state)
    {
        if (ReferenceEquals(_current, state) is false)
        {
            return;
        }

        owner.Record("transaction.rollback");
        RollbackCount++;
        RolledBackTransactionIds.Add(state.Id);
        owner.RolledBackCalls.AddRange(state.Calls);
        _current = null;
    }
}

internal sealed class RecordingFileAnalysisUnitOfWork(
    FileAnalysisTestHarness owner,
    RecordingFileAnalysisTransaction transaction) : IUnitOfWork
{
    public Task<Result<int>> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        var transactionId = transaction.RequireActive();
        owner.Record("save");
        var save = new RecordedSave(
            owner.Saves.Count + 1,
            transactionId,
            owner.AnalysisAdds.Count(item => item.TransactionId == transactionId),
            owner.AnalysisUpdates.Count(item => item.TransactionId == transactionId),
            owner.FileUpdates.Count(item => item.TransactionId == transactionId),
            owner.PlannedEvents.Count(item => item.TransactionId == transactionId),
            owner.OutcomeEvents.Count(item => item.TransactionId == transactionId),
            owner.ScanEvents.Count(item => item.TransactionId == transactionId),
            owner.TagEvents.Count(item => item.TransactionId == transactionId),
            owner.TagAdds.Count(item => item.TransactionId == transactionId),
            owner.Audits.Count(item => item.TransactionId == transactionId),
            owner.Detections.Count(item => item.TransactionId == transactionId),
            owner.TagCreates.Count(item => item.TransactionId == transactionId),
            owner.TagUpdates.Count(item => item.TransactionId == transactionId),
            owner.TagCreatedEvents.Count(item => item.TransactionId == transactionId));
        owner.Saves.Add(save);
        var failure = owner.SaveOutcomes.Count > 0 ? owner.SaveOutcomes.Dequeue() : null;
        if (failure is null)
        {
            owner.AssignSavedTagIds(transactionId);
        }

        return Task.FromResult(failure is null ? Result.Ok(0) : Result.Fail<int>(failure));
    }
}
