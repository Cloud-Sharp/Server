using CloudSharp.Core.Domain.Common.Event;
using CloudSharp.Core.Domain.Files.Event;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Domain.DirectoryEntries;
using FluentResults;
using FluentValidation;

namespace CloudSharp.Core.Domain.Files;

/// <summary>
/// 업로드 확정 시 등록되는 파일. 접근 판단은 이 파일의 상태와 호출자가 넘긴 시스템 바이러스 스캔 설정에 근거한다.
/// 접근 상태는 저장하지 않고 스캔 설정으로 계산한다.
/// </summary>
public sealed class File : AggregateRoot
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

    /// <summary>시스템 어드민이 악성 판정 파일의 제한을 해제한 시각이다. MALICIOUS 판정에만 값이 있다.</summary>
    public DateTimeOffset? MalwareReleasedAt { get; private set; }

    private File(DirectoryEntry entry) => _entry = entry;

    /// <summary>스캔이 켜져 있으면 검사 대기(PENDING), 꺼져 있으면 검사 안 함(SKIPPED)으로 시작한다.</summary>
    public static Result<File> Create(
        long spaceId, long mountId, long? parentFolderId, long createdByUserId, string? name,
        string storageProvider, string storageObjectKey, long sizeBytes, bool malwareScanEnabled, DateTimeOffset now,
        string? mimeType = null, string? sha256Checksum = null, ContentLocation location = default)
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
            ScanStatus = malwareScanEnabled ? FileScanStatus.Pending : FileScanStatus.Skipped,
        };

        var validation = MetadataValidator.Validate(file);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<File>();
        }
        file.Raise(new FileCreated(file.PublicId, file.Version, location.SpacePublicId, location.MountPublicId, now));
        return Result.Ok(file);
    }

    public static File Reconstitute(
        long id, Guid publicId, long spaceId, long mountId, long? parentFolderId, long createdByUserId,
        string name, string normalizedName, string storageProvider, string storageObjectKey,
        long sizeBytes, string? mimeType, string? sha256Checksum, ContentLifecycleStatus lifecycleStatus,
        FileScanStatus scanStatus, DateTimeOffset? malwareReleasedAt, long? trashOperationId, long version,
        DateTimeOffset createdAt, DateTimeOffset updatedAt, DateTimeOffset? trashedAt, DateTimeOffset? purgedAt)
    {
        if (string.IsNullOrWhiteSpace(storageProvider) || string.IsNullOrWhiteSpace(storageObjectKey) || sizeBytes < 0)
        {
            throw new ArgumentException("Invalid file storage reference or size.");
        }

        if (!Enum.IsDefined(scanStatus) || (malwareReleasedAt.HasValue && scanStatus != FileScanStatus.Malicious))
        {
            throw new ArgumentException("Invalid file scan state or malware release.");
        }

        if (malwareReleasedAt is { } releasedAt
            && (releasedAt.Offset != TimeSpan.Zero || releasedAt < createdAt || releasedAt > updatedAt))
        {
            throw new ArgumentException("Invalid malware release timestamp.", nameof(malwareReleasedAt));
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
            MalwareReleasedAt = malwareReleasedAt,
        };
    }

    public Result Rename(string? name, DateTimeOffset now, ContentLocation location = default) =>
        ChangeMetadata(() => _entry.Rename(name, now), location, now);

    public Result MoveTo(long? parentFolderId, DateTimeOffset now, ContentLocation location = default) =>
        ChangeMetadata(() => _entry.MoveTo(parentFolderId, now), location, now);

    public Result UpdateNameAndParent(string? name, long? parentFolderId, DateTimeOffset now,
        ContentLocation location = default) =>
        ChangeMetadata(() => _entry.UpdateNameAndParent(name, parentFolderId, now), location, now);

    private Result ChangeMetadata(Func<Result> change, ContentLocation location, DateTimeOffset now)
    {
        var oldName = Name;
        var oldParent = ParentFolderId;
        var result = change();
        if (result.IsSuccess)
        {
            if (oldName != Name)
            {
                Raise(new FileRenamed(PublicId, Version, location.SpacePublicId, location.MountPublicId, now));
            }
            if (oldParent != ParentFolderId)
            {
                Raise(new FileMoved(PublicId, Version, location.SpacePublicId, location.MountPublicId, now));
            }
        }
        return result;
    }

    public Result BeginTrash(long operationId, DateTimeOffset now) => _entry.BeginTrash(operationId, now);

    public Result MarkTrashed(DateTimeOffset now) => _entry.MarkTrashed(now);

    /// <summary>루트의 복원 위치와 이름을 먼저 반영하고 원래 TRASH 작업 참조를 보존한다.</summary>
    public Result BeginRestore(long? parentFolderId, string? name, DateTimeOffset now) =>
        _entry.BeginRestore(parentFolderId, name, now);

    public Result MarkRestored(DateTimeOffset now) => _entry.MarkRestored(now);

    public Result Restore(long? parentFolderId, string? name, DateTimeOffset now) => _entry.Restore(parentFolderId, name, now);

    public Result BeginPurge(long operationId, DateTimeOffset now) => _entry.BeginPurge(operationId, now);

    public Result MarkPurged(DateTimeOffset now) => _entry.MarkPurged(now);

    public Result MarkScanPassed(DateTimeOffset now, ContentLocation location = default) =>
        SettlePendingScan(FileScanStatus.Passed, now, location);

    public Result MarkScanFailed(DateTimeOffset now, ContentLocation location = default) =>
        SettlePendingScan(FileScanStatus.Failed, now, location);

    /// <summary>악성 판정만 기록한다. 접근 제한은 스캔 설정으로 계산한다.</summary>
    public Result MarkScanMalicious(DateTimeOffset now, ContentLocation location = default, Guid uploaderPublicId = default) =>
        SettlePendingScan(FileScanStatus.Malicious, now, location, uploaderPublicId);

    /// <summary>스캔을 끌 때 대기 중인 검사를 검사 안 함으로 바꾼다.</summary>
    public Result SkipScan(DateTimeOffset now) => SettlePendingScan(FileScanStatus.Skipped, now);

    /// <summary>기술적 실패(FAILED) 파일만 재검사 대기(PENDING)로 되돌린다.</summary>
    public Result RequestRescan(DateTimeOffset now)
    {
        if (ScanStatus != FileScanStatus.Failed
            || LifecycleStatus is ContentLifecycleStatus.Purging or ContentLifecycleStatus.Purged)
        {
            return Result.Fail(new ContentError(
                ErrorCodes.File.InvalidStatus, "Only a technically failed scan on a file that is not being purged can be rescanned."));
        }

        return _entry.ApplyChange(now, () => ScanStatus = FileScanStatus.Pending);
    }

    /// <summary>악성 판정 파일의 제한을 해제한다. 이미 해제된 파일은 바꾸지 않는다. 해제 취소는 없다.</summary>
    public Result ReleaseMalware(DateTimeOffset now, ContentLocation location = default, Guid uploaderPublicId = default)
    {
        if (ScanStatus != FileScanStatus.Malicious || LifecycleStatus == ContentLifecycleStatus.Purged)
        {
            return Result.Fail(new ContentError(
                ErrorCodes.File.InvalidStatus, "Only a malicious file that has not been purged can be released."));
        }

        var before = Version;
        var result = _entry.ApplyChange(now, () => MalwareReleasedAt = now, hasChange: MalwareReleasedAt is null);
        if (result.IsSuccess && before != Version)
        {
            Raise(new FileMalwareReleased(PublicId, Version, location.SpacePublicId, location.MountPublicId, uploaderPublicId, now));
        }
        return result;
    }

    /// <summary>
    /// 태그 집합이 바뀐 것(사용자 교체·자동 적용)을 기록하고 버전을 올린다. 영구 삭제 중이거나 삭제된 파일에는 허용하지 않는다.
    /// 사용자 교체에 필요한 활성 상태와 조상 확인은 유즈케이스가 맡는다.
    /// </summary>
    public Result MarkTagsChanged(DateTimeOffset now, ContentLocation location = default)
    {
        if (LifecycleStatus is ContentLifecycleStatus.Purging or ContentLifecycleStatus.Purged)
        {
            return Result.Fail(new ContentError(
                ErrorCodes.File.InvalidStatus, "Tags cannot change on a file that is being purged."));
        }

        var result = _entry.ApplyChange(now, static () => { });
        if (result.IsSuccess)
        {
            Raise(new FileTagsChanged(PublicId, Version, location.SpacePublicId, location.MountPublicId, now));
        }
        return result;
    }

    /// <summary>스캔이 켜져 있고 해제되지 않은 악성 판정 파일만 대응 단계에 따른 상태가 된다.</summary>
    public FileAccessStatus GetAccessStatus(MalwareScanPolicy policy) =>
        FileAccessPolicy.Evaluate(ScanStatus, MalwareReleasedAt, policy);

    public Result CanDownload(MalwareScanPolicy policy) => EvaluateAccess(policy, blockedWhenRestricted: false);

    public Result CanPreview(MalwareScanPolicy policy) => EvaluateAccess(policy, blockedWhenRestricted: true);

    public Result CanShare(MalwareScanPolicy policy) => EvaluateAccess(policy, blockedWhenRestricted: true);

    private Result SettlePendingScan(FileScanStatus scanStatus, DateTimeOffset now,
        ContentLocation location = default, Guid uploaderPublicId = default)
    {
        if (ScanStatus != FileScanStatus.Pending || LifecycleStatus == ContentLifecycleStatus.Purged)
        {
            return Result.Fail(new ContentError(
                ErrorCodes.File.InvalidStatus, "Only a pending scan on a file that has not been purged can be settled."));
        }

        var result = _entry.ApplyChange(now, () => ScanStatus = scanStatus);
        if (result.IsSuccess && scanStatus != FileScanStatus.Skipped)
        {
            var (space, mount) = location;
            Raise(scanStatus switch
            {
                FileScanStatus.Passed => new FileScanPassed(PublicId, Version, space, mount, now),
                FileScanStatus.Failed => new FileScanFailed(PublicId, Version, space, mount, now),
                FileScanStatus.Malicious => new FileMalwareDetected(PublicId, Version, space, mount, uploaderPublicId, now),
                _ => throw new InvalidOperationException("Unsupported scan outcome."),
            });
        }
        return result;
    }

    private Result EvaluateAccess(MalwareScanPolicy policy, bool blockedWhenRestricted)
    {
        ArgumentNullException.ThrowIfNull(policy);

        if (LifecycleStatus != ContentLifecycleStatus.Active)
        {
            return Result.Fail(new ContentError(ErrorCodes.File.InvalidStatus, "File access requires an active file."));
        }

        return GetAccessStatus(policy) switch
        {
            FileAccessStatus.Quarantined => Result.Fail(new ContentError(
                ErrorCodes.File.Quarantined, "The malware response level quarantines this file.")),
            FileAccessStatus.Restricted when blockedWhenRestricted => Result.Fail(new ContentError(
                ErrorCodes.File.MalwareRestricted, "The malware response level restricts this access.")),
            _ => Result.Ok(),
        };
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
