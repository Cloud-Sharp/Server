using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using FluentResults;
using FluentValidation;

namespace CloudSharp.Core.Domain.DirectoryEntries;

internal sealed class DirectoryEntry
{
    private static readonly DirectoryEntryCreateValidator CreateValidator = new();
    private static readonly DirectoryEntryNameValidator NameValidator = new();

    public long Id { get; private set; }
    public Guid PublicId { get; private set; }
    public long SpaceId { get; private set; }
    public long MountId { get; private set; }
    public long? ParentFolderId { get; private set; }
    public long CreatedByUserId { get; private set; }
    public string Name { get; private set; } = null!;
    public string NormalizedName { get; private set; } = null!;
    public ContentLifecycleStatus Status { get; private set; }
    public long? TrashOperationId { get; private set; }
    public long Version { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public DateTimeOffset? TrashedAt { get; private set; }
    public DateTimeOffset? PurgedAt { get; private set; }

    private readonly string _invalidStatusCode;

    private DirectoryEntry(string invalidStatusCode) => _invalidStatusCode = invalidStatusCode;

    internal static Result<DirectoryEntry> Create(
        long spaceId, long mountId, long? parentFolderId, long createdByUserId, string? name,
        string invalidStatusCode, DateTimeOffset now)
    {
        var entry = new DirectoryEntry(invalidStatusCode)
        {
            SpaceId = spaceId,
            MountId = mountId,
            ParentFolderId = parentFolderId,
            CreatedByUserId = createdByUserId,
            Name = name?.Trim() ?? string.Empty,
            Status = ContentLifecycleStatus.Active,
            Version = 1,
            CreatedAt = now,
            UpdatedAt = now,
        };

        var validation = CreateValidator.Validate(entry);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<DirectoryEntry>();
        }

        entry.PublicId = Guid.CreateVersion7();
        entry.NormalizedName = entry.Name.ToUpperInvariant();
        return Result.Ok(entry);
    }

    internal static DirectoryEntry Reconstitute(
        long id, Guid publicId, long spaceId, long mountId, long? parentFolderId, long createdByUserId,
        string name, string normalizedName, ContentLifecycleStatus status, long? trashOperationId, long version,
        DateTimeOffset createdAt, DateTimeOffset updatedAt, DateTimeOffset? trashedAt, DateTimeOffset? purgedAt,
        string invalidStatusCode)
    {
        if (id < 0 || publicId == Guid.Empty || spaceId <= 0 || mountId <= 0 || createdByUserId <= 0
            || parentFolderId is <= 0 || trashOperationId is <= 0 || version < 1)
        {
            throw new ArgumentException("Invalid directory entry identity, reference or version.");
        }

        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(normalizedName))
        {
            throw new ArgumentException("Directory entry names must not be blank.");
        }

        var wasTrashed = status is ContentLifecycleStatus.Trashed or ContentLifecycleStatus.Restoring
            or ContentLifecycleStatus.Purging or ContentLifecycleStatus.Purged;
        if (!Enum.IsDefined(status) || wasTrashed != trashedAt.HasValue
            || (status == ContentLifecycleStatus.Purged) != purgedAt.HasValue)
        {
            throw new ArgumentException("Invalid directory entry lifecycle snapshot.", nameof(status));
        }

        if (createdAt.Offset != TimeSpan.Zero || updatedAt.Offset != TimeSpan.Zero || updatedAt < createdAt
            || !IsValidTimestamp(trashedAt, createdAt, updatedAt)
            || !IsValidTimestamp(purgedAt, trashedAt ?? createdAt, updatedAt))
        {
            throw new ArgumentException("Invalid directory entry timestamps.");
        }

        return new DirectoryEntry(invalidStatusCode)
        {
            Id = id,
            PublicId = publicId,
            SpaceId = spaceId,
            MountId = mountId,
            ParentFolderId = parentFolderId,
            CreatedByUserId = createdByUserId,
            Name = name,
            NormalizedName = normalizedName,
            Status = status,
            TrashOperationId = trashOperationId,
            Version = version,
            CreatedAt = createdAt,
            UpdatedAt = updatedAt,
            TrashedAt = trashedAt,
            PurgedAt = purgedAt,
        };
    }

    internal Result Rename(string? name, DateTimeOffset now)
    {
        if (Status != ContentLifecycleStatus.Active)
        {
            return InvalidStatus(ContentLifecycleStatus.Active);
        }

        var newName = name?.Trim() ?? string.Empty;
        var validation = NameValidator.Validate(newName);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult();
        }

        return ApplyChange(now, () => SetName(newName), hasChange: newName != Name);
    }

    internal Result MoveTo(long? parentFolderId, DateTimeOffset now)
    {
        if (Status != ContentLifecycleStatus.Active)
        {
            return InvalidStatus(ContentLifecycleStatus.Active);
        }

        if (parentFolderId is <= 0)
        {
            return InvalidReference("Parent folder id must be positive when supplied.");
        }

        return ApplyChange(now, () => ParentFolderId = parentFolderId, hasChange: ParentFolderId != parentFolderId);
    }

    internal Result UpdateNameAndParent(string? name, long? parentFolderId, DateTimeOffset now)
    {
        if (Status != ContentLifecycleStatus.Active)
        {
            return InvalidStatus(ContentLifecycleStatus.Active);
        }

        if (parentFolderId is <= 0)
        {
            return InvalidReference("Parent folder id must be positive when supplied.");
        }

        var newName = Name;
        if (name is not null)
        {
            newName = name.Trim();
            var validation = NameValidator.Validate(newName);
            if (!validation.IsValid)
            {
                return validation.ToFailureResult();
            }
        }

        return ApplyChange(now, () =>
        {
            SetName(newName);
            ParentFolderId = parentFolderId;
        }, hasChange: newName != Name || ParentFolderId != parentFolderId);
    }

    internal Result BeginTrash(long operationId, DateTimeOffset now) =>
        BeginOperation(ContentLifecycleStatus.Active, ContentLifecycleStatus.Trashing, operationId, now);

    internal Result MarkTrashed(DateTimeOffset now) =>
        ChangeLifecycle(ContentLifecycleStatus.Trashing, ContentLifecycleStatus.Trashed, now, () => TrashedAt = now);

    internal Result BeginPurge(long operationId, DateTimeOffset now) =>
        BeginOperation(ContentLifecycleStatus.Trashed, ContentLifecycleStatus.Purging, operationId, now);

    internal Result MarkPurged(DateTimeOffset now) =>
        ChangeLifecycle(ContentLifecycleStatus.Purging, ContentLifecycleStatus.Purged, now, () => PurgedAt = now);

    internal Result BeginRestore(long? parentFolderId, string? name, DateTimeOffset now) =>
        RestoreAt(parentFolderId, name, ContentLifecycleStatus.Restoring, now);

    internal Result MarkRestored(DateTimeOffset now) =>
        ChangeLifecycle(ContentLifecycleStatus.Restoring, ContentLifecycleStatus.Active, now, ClearTrashState);

    internal Result Restore(long? parentFolderId, string? name, DateTimeOffset now) =>
        RestoreAt(parentFolderId, name ?? string.Empty, ContentLifecycleStatus.Active, now);

    private Result RestoreAt(long? parentFolderId, string? name, ContentLifecycleStatus next, DateTimeOffset now)
    {
        if (Status != ContentLifecycleStatus.Trashed)
        {
            return InvalidStatus(ContentLifecycleStatus.Trashed);
        }

        if (next == ContentLifecycleStatus.Restoring && TrashOperationId is null)
        {
            return Result.Fail(new ContentError(ErrorCodes.Content.InvalidState, "Root restoration requires its original trash operation."));
        }

        if (parentFolderId is <= 0)
        {
            return InvalidReference("Parent folder id must be positive when supplied.");
        }

        var newName = name?.Trim();
        if (newName is not null)
        {
            var validation = NameValidator.Validate(newName);
            if (!validation.IsValid)
            {
                return validation.ToFailureResult();
            }
        }

        return ApplyChange(now, () =>
        {
            if (newName is not null)
            {
                SetName(newName);
            }

            ParentFolderId = parentFolderId;
            Status = next;
            if (next == ContentLifecycleStatus.Active)
            {
                ClearTrashState();
            }
        });
    }

    internal Result ApplyChange(DateTimeOffset now, Action change, bool hasChange = true)
    {
        if (now.Offset != TimeSpan.Zero || now < UpdatedAt)
        {
            return Result.Fail(new ContentError(ErrorCodes.Content.InvalidState, "Operation requires UTC now at or after UpdatedAt."));
        }

        if (!hasChange)
        {
            return Result.Ok();
        }

        if (Version == long.MaxValue)
        {
            return Result.Fail(new ContentError(ErrorCodes.Content.InvalidState, "Content version cannot be advanced further."));
        }

        change();
        Version++;
        UpdatedAt = now;
        return Result.Ok();
    }

    private Result BeginOperation(ContentLifecycleStatus current, ContentLifecycleStatus next, long operationId, DateTimeOffset now)
    {
        if (operationId <= 0)
        {
            return InvalidReference("Trash operation id must be positive.");
        }

        return ChangeLifecycle(current, next, now, () => TrashOperationId = operationId);
    }

    private Result ChangeLifecycle(ContentLifecycleStatus current, ContentLifecycleStatus next, DateTimeOffset now, Action change)
    {
        if (Status != current)
        {
            return InvalidStatus(current);
        }

        return ApplyChange(now, () =>
        {
            change();
            Status = next;
        });
    }

    private void SetName(string name)
    {
        Name = name;
        NormalizedName = name.ToUpperInvariant();
    }

    private void ClearTrashState()
    {
        TrashOperationId = null;
        TrashedAt = null;
    }

    private Result InvalidStatus(ContentLifecycleStatus expected) =>
        Result.Fail(new ContentError(_invalidStatusCode, $"Operation requires content in {expected} status."));

    private static Result InvalidReference(string message) =>
        Result.Fail(new ContentError(ErrorCodes.Content.InvalidReference, message));

    private static bool IsValidTimestamp(DateTimeOffset? value, DateTimeOffset earliest, DateTimeOffset latest) =>
        value is not { } timestamp || (timestamp.Offset == TimeSpan.Zero && timestamp >= earliest && timestamp <= latest);
}

internal sealed class DirectoryEntryCreateValidator : AbstractValidator<DirectoryEntry>
{
    public DirectoryEntryCreateValidator()
    {
        RuleFor(entry => entry.SpaceId).GreaterThan(0).WithErrorCode(ErrorCodes.Content.InvalidReference);
        RuleFor(entry => entry.MountId).GreaterThan(0).WithErrorCode(ErrorCodes.Content.InvalidReference);
        RuleFor(entry => entry.ParentFolderId).GreaterThan(0).WithErrorCode(ErrorCodes.Content.InvalidReference);
        RuleFor(entry => entry.CreatedByUserId).GreaterThan(0).WithErrorCode(ErrorCodes.Content.InvalidReference);
        RuleFor(entry => entry.Name).SetValidator(new DirectoryEntryNameValidator());
        RuleFor(entry => entry.CreatedAt).Must(now => now.Offset == TimeSpan.Zero)
            .WithErrorCode(ErrorCodes.Content.InvalidState).WithMessage("CreatedAt must be UTC.");
    }
}

internal sealed class DirectoryEntryNameValidator : AbstractValidator<string>
{
    public DirectoryEntryNameValidator()
    {
        RuleFor(name => name)
            .NotEmpty().WithErrorCode(ErrorCodes.Content.NameInvalid)
            .MaximumLength(255).WithErrorCode(ErrorCodes.Content.NameInvalid)
            .Must(name => name is not ("." or "..")
                && name.IndexOfAny(['/', '\\', '<', '>', ':', '"', '|', '?', '*']) < 0
                && !name.Any(char.IsControl))
            .WithErrorCode(ErrorCodes.Content.NameInvalid)
            .WithMessage("Name must be a single file or folder name without reserved characters.");
    }
}
