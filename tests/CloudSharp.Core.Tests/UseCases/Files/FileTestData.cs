using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Files;
using CloudSharp.TestSupport.Fakes;
using FluentResults;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;
using static CloudSharp.Core.Tests.UseCases.Folders.FolderTestData;
using File = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Core.Tests.UseCases.Files;

internal static class FileTestData
{
    public const string Checksum = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    public const string FileName = "Report.pdf";

    public static FileReadSnapshot StoredFile(
        long id = 801,
        FolderReadSnapshot? parent = null,
        string name = FileName,
        ContentLifecycleStatus status = ContentLifecycleStatus.Active,
        FileScanStatus scanStatus = FileScanStatus.Pending,
        long mountId = MountId,
        string? checksum = Checksum,
        DateTimeOffset? malwareReleasedAt = null,
        long version = 19)
    {
        var wasTrashed = status is ContentLifecycleStatus.Trashed or ContentLifecycleStatus.Restoring
            or ContentLifecycleStatus.Purging or ContentLifecycleStatus.Purged;
        var file = File.Reconstitute(
            id, PublicId(450_000 + id), SpaceId, mountId, parent?.Folder.Id, ActorUserId,
            name, name.ToUpperInvariant(), "test-storage", $"objects/{id}",
            204800, "application/pdf", checksum, status, scanStatus, malwareReleasedAt,
            status == ContentLifecycleStatus.Active ? null : 900,
            version, Now.AddDays(-3), Now.AddDays(-1),
            wasTrashed ? Now.AddDays(-2) : null, status == ContentLifecycleStatus.Purged ? Now.AddDays(-1) : null);
        return new FileReadSnapshot(file, parent?.Folder.PublicId);
    }

    public static File Copy(File file) =>
        File.Reconstitute(
            file.Id, file.PublicId, file.SpaceId, file.MountId, file.ParentFolderId, file.CreatedByUserId,
            file.Name, file.NormalizedName, file.StorageProvider, file.StorageObjectKey,
            file.SizeBytes, file.MimeType, file.Sha256Checksum, file.LifecycleStatus, file.ScanStatus, file.MalwareReleasedAt,
            file.TrashOperationId, file.Version, file.CreatedAt, file.UpdatedAt, file.TrashedAt, file.PurgedAt);
}

internal sealed class RecordingMalwareScanPolicyReader(MalwareScanPolicy? policy = null) : IMalwareScanPolicyReader
{
    public MalwareScanPolicy Policy { get; set; } = policy ?? MalwareScanPolicy.Default;
    public int ReadCount { get; private set; }
    public IError? Failure { get; set; }

    public Task<Result<MalwareScanPolicy>> ReadAsync(CancellationToken cancellationToken = default)
    {
        ReadCount++;
        return Task.FromResult(Failure is { } failure ? Result.Fail<MalwareScanPolicy>(failure) : Result.Ok(Policy));
    }
}

internal sealed class RecordingFileReader(params FileReadSnapshot[] snapshots) : IFileReader
{
    private readonly Dictionary<(long MountId, Guid FilePublicId), FileReadSnapshot> _snapshots =
        snapshots.ToDictionary(snapshot => (snapshot.File.MountId, snapshot.File.PublicId));

    public List<(long MountId, Guid FilePublicId)> Reads { get; } = [];
    public IError? Failure { get; set; }

    public void Seed(FileReadSnapshot snapshot) =>
        _snapshots[(snapshot.File.MountId, snapshot.File.PublicId)] = snapshot;

    public Task<Result<FileReadSnapshot?>> ReadAsync(
        long mountId,
        Guid filePublicId,
        CancellationToken cancellationToken = default)
    {
        Reads.Add((mountId, filePublicId));
        if (Failure is { } failure)
        {
            return Task.FromResult(Result.Fail<FileReadSnapshot?>(failure));
        }

        var snapshot = _snapshots.GetValueOrDefault((mountId, filePublicId));
        return Task.FromResult(Result.Ok(snapshot is null ? null : snapshot with { File = FileTestData.Copy(snapshot.File) }));
    }

    public Task<Result<File?>> FindByIdAsync(long fileId, CancellationToken cancellationToken = default)
    {
        if (Failure is { } failure)
        {
            return Task.FromResult(Result.Fail<File?>(failure));
        }

        var snapshot = _snapshots.Values.FirstOrDefault(candidate => candidate.File.Id == fileId);
        return Task.FromResult(Result.Ok(snapshot is null ? null : FileTestData.Copy(snapshot.File)));
    }
}

internal sealed class RecordingFileAnnotationReader(FakePersistenceSession? session = null) : IFileAnnotationReader
{
    private readonly Dictionary<long, FileAnnotationSnapshot> _annotations = [];

    public List<long[]> Reads { get; } = [];
    public IError? Failure { get; set; }

    public void Seed(long fileId, FileAnnotationSnapshot annotation) => _annotations[fileId] = annotation;

    public Task<Result<IReadOnlyDictionary<long, FileAnnotationSnapshot>>> ReadAsync(
        IReadOnlyCollection<long> fileIds,
        CancellationToken cancellationToken = default)
    {
        if (session?.IsTransactionActive is false)
        {
            throw new InvalidOperationException("Reading update annotations requires an active transaction.");
        }

        Reads.Add(fileIds.ToArray());
        if (Failure is { } failure)
        {
            return Task.FromResult(Result.Fail<IReadOnlyDictionary<long, FileAnnotationSnapshot>>(failure));
        }

        IReadOnlyDictionary<long, FileAnnotationSnapshot> annotations =
            _annotations.Where(annotation => fileIds.Contains(annotation.Key)).ToDictionary();
        return Task.FromResult(Result.Ok(annotations));
    }
}
