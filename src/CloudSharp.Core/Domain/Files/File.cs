using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Domain.DirectoryEntries;
using FluentResults;
using FluentValidation;

namespace CloudSharp.Core.Domain.Files;

/// <summary>업로드 확정 시 등록되는 파일. 접근 판단은 이 파일의 상태에만 근거한다.</summary>
public sealed class File
{
    private static readonly FileMetadataValidator MetadataValidator = new();
    private readonly DirectoryEntry _entry;

    public long Id => _entry.Id;
    public Guid PublicId => _entry.PublicId;
    public long SpaceId => _entry.SpaceId;
    public long MountId => _entry.MountId;
    public long? ParentFolderId => _entry.ParentFolderId;
    public long CreatedByUserId => _entry.CreatedByUserId;
    public string Name => _entry.Name;
    public string NormalizedName => _entry.NormalizedName;
    public ContentLifecycleStatus LifecycleStatus => _entry.Status;
    public long? TrashOperationId => _entry.TrashOperationId;
    public long Version => _entry.Version;
    public DateTimeOffset CreatedAt => _entry.CreatedAt;
    public DateTimeOffset UpdatedAt => _entry.UpdatedAt;
    public DateTimeOffset? TrashedAt => _entry.TrashedAt;
    public DateTimeOffset? PurgedAt => _entry.PurgedAt;

    public string StorageProvider { get; private set; } = null!;
    public string StorageObjectKey { get; private set; } = null!;
    public long SizeBytes { get; private set; }
    public string? MimeType { get; private set; }
    public string? Sha256Checksum { get; private set; }
    public FileScanStatus ScanStatus { get; private set; }
    public FileAccessStatus AccessStatus { get; private set; }

    private File(DirectoryEntry entry) => _entry = entry;

    public static Result<File> Create(
        long spaceId, long mountId, long? parentFolderId, long createdByUserId, string? name,
        string storageProvider, string storageObjectKey, long sizeBytes, DateTimeOffset now,
        string? mimeType = null, string? sha256Checksum = null)
    {
        var entry = DirectoryEntry.Create(
            spaceId, mountId, parentFolderId, createdByUserId, name, ErrorCodes.File.InvalidStatus, now);
        if (entry.IsFailed)
        {
            return Result.Fail<File>(entry.Errors);
        }

        var file = new File(entry.Value)
        {
            StorageProvider = storageProvider,
            StorageObjectKey = storageObjectKey,
            SizeBytes = sizeBytes,
            MimeType = mimeType,
            Sha256Checksum = sha256Checksum,
            ScanStatus = FileScanStatus.Pending,
            AccessStatus = FileAccessStatus.Available,
        };

        var validation = MetadataValidator.Validate(file);
        return validation.IsValid ? Result.Ok(file) : validation.ToFailureResult<File>();
    }

    public static File Reconstitute(
        long id, Guid publicId, long spaceId, long mountId, long? parentFolderId, long createdByUserId,
        string name, string normalizedName, string storageProvider, string storageObjectKey,
        long sizeBytes, string? mimeType, string? sha256Checksum, ContentLifecycleStatus lifecycleStatus,
        FileScanStatus scanStatus, FileAccessStatus accessStatus, long? trashOperationId, long version,
        DateTimeOffset createdAt, DateTimeOffset updatedAt, DateTimeOffset? trashedAt, DateTimeOffset? purgedAt)
    {
        if (string.IsNullOrWhiteSpace(storageProvider) || string.IsNullOrWhiteSpace(storageObjectKey) || sizeBytes < 0)
        {
            throw new ArgumentException("Invalid file storage reference or size.");
        }

        if (!Enum.IsDefined(scanStatus) || !Enum.IsDefined(accessStatus)
            || (scanStatus == FileScanStatus.Malicious) != (accessStatus == FileAccessStatus.Quarantined))
        {
            throw new ArgumentException("Invalid file scan or access state.");
        }

        var entry = DirectoryEntry.Reconstitute(
            id, publicId, spaceId, mountId, parentFolderId, createdByUserId, name, normalizedName, lifecycleStatus,
            trashOperationId, version, createdAt, updatedAt, trashedAt, purgedAt, ErrorCodes.File.InvalidStatus);

        return new File(entry)
        {
            StorageProvider = storageProvider,
            StorageObjectKey = storageObjectKey,
            SizeBytes = sizeBytes,
            MimeType = mimeType,
            Sha256Checksum = sha256Checksum,
            ScanStatus = scanStatus,
            AccessStatus = accessStatus,
        };
    }

    public Result Rename(string? name, DateTimeOffset now) => _entry.Rename(name, now);

    public Result MoveTo(long? parentFolderId, DateTimeOffset now) => _entry.MoveTo(parentFolderId, now);

    public Result BeginTrash(long operationId, DateTimeOffset now) => _entry.BeginTrash(operationId, now);

    public Result MarkTrashed(DateTimeOffset now) => _entry.MarkTrashed(now);

    public Result Restore(long? parentFolderId, string? name, DateTimeOffset now) => _entry.Restore(parentFolderId, name, now);

    public Result BeginPurge(long operationId, DateTimeOffset now) => _entry.BeginPurge(operationId, now);

    public Result MarkPurged(DateTimeOffset now) => _entry.MarkPurged(now);

    public Result MarkScanPassed(DateTimeOffset now) => FinishScan(FileScanStatus.Passed, now);

    public Result MarkScanFailed(DateTimeOffset now) => FinishScan(FileScanStatus.Failed, now);

    public Result Quarantine(DateTimeOffset now) => FinishScan(FileScanStatus.Malicious, now);

    public Result CanDownload() => EvaluateAccess();

    public Result CanShare() => EvaluateAccess();

    public Result CanPreview() => EvaluateAccess();

    private Result FinishScan(FileScanStatus scanStatus, DateTimeOffset now)
    {
        if (ScanStatus != FileScanStatus.Pending || LifecycleStatus == ContentLifecycleStatus.Purged)
        {
            return Result.Fail(new ContentError(ErrorCodes.File.InvalidStatus, "Only a pending scan on a file that has not been purged can be completed."));
        }

        return _entry.ApplyChange(now, () =>
        {
            ScanStatus = scanStatus;
            if (scanStatus == FileScanStatus.Malicious)
            {
                AccessStatus = FileAccessStatus.Quarantined;
            }
        });
    }

    private Result EvaluateAccess()
    {
        if (LifecycleStatus != ContentLifecycleStatus.Active)
        {
            return Result.Fail(new ContentError(ErrorCodes.File.InvalidStatus, "File access requires an active file."));
        }

        return AccessStatus == FileAccessStatus.Quarantined
            ? Result.Fail(new ContentError(ErrorCodes.File.Quarantined, "The file is quarantined."))
            : Result.Ok();
    }
}

internal sealed class FileMetadataValidator : AbstractValidator<File>
{
    public FileMetadataValidator()
    {
        RuleFor(file => file.StorageProvider)
            .NotEmpty().WithErrorCode(ErrorCodes.File.StorageInvalid)
            .MaximumLength(30).WithErrorCode(ErrorCodes.File.StorageInvalid);
        RuleFor(file => file.StorageObjectKey)
            .NotEmpty().WithErrorCode(ErrorCodes.File.StorageInvalid)
            .MaximumLength(512).WithErrorCode(ErrorCodes.File.StorageInvalid);
        RuleFor(file => file.SizeBytes).GreaterThanOrEqualTo(0).WithErrorCode(ErrorCodes.File.MetadataInvalid);
        RuleFor(file => file.MimeType)
            .NotEmpty().WithErrorCode(ErrorCodes.File.MetadataInvalid)
            .MaximumLength(255).WithErrorCode(ErrorCodes.File.MetadataInvalid)
            .When(file => file.MimeType is not null);
        RuleFor(file => file.Sha256Checksum)
            .Matches(@"\A[0-9a-f]{64}\z").WithErrorCode(ErrorCodes.File.MetadataInvalid);
    }
}
