using CloudSharp.Core.Domain.Common.Event;
using CloudSharp.Core.Domain.Folders.Event;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using FluentResults;

namespace CloudSharp.Core.Domain.Folders;

/// <summary>Mount 안의 논리 폴더. 부모의 소속, 조상 관계, 형제 이름 충돌은 유즈케이스에서 확인한다.</summary>
public sealed class Folder : AggregateRoot
{
    private readonly DirectoryEntry _entry;

    public long Id => _entry.Id;
    public Guid PublicId => _entry.PublicId;
    public long SpaceId => _entry.SpaceId;
    public long MountId => _entry.MountId;
    public long? ParentFolderId => _entry.ParentFolderId;
    public long CreatedByUserId => _entry.CreatedByUserId;
    public string Name => _entry.Name;
    public string NormalizedName => _entry.NormalizedName;
    public ContentLifecycleStatus Status => _entry.Status;
    public long? TrashOperationId => _entry.TrashOperationId;
    public long Version => _entry.Version;
    public DateTimeOffset CreatedAt => _entry.CreatedAt;
    public DateTimeOffset UpdatedAt => _entry.UpdatedAt;
    public DateTimeOffset? TrashedAt => _entry.TrashedAt;
    public DateTimeOffset? PurgedAt => _entry.PurgedAt;

    private Folder(DirectoryEntry entry) => _entry = entry;

    public static Result<Folder> Create(
        long spaceId, long mountId, long? parentFolderId, long createdByUserId, string? name, DateTimeOffset now,
        ContentLocation location = default) =>
        DirectoryEntry.Create(spaceId, mountId, parentFolderId, createdByUserId, name, ErrorCodes.Folder.InvalidStatus, now)
            .Map(entry =>
            {
                var folder = new Folder(entry);
                folder.Raise(new FolderCreated(folder.PublicId, folder.Version, location.SpacePublicId, location.MountPublicId, now));
                return folder;
            });

    public static Folder Reconstitute(
        long id, Guid publicId, long spaceId, long mountId, long? parentFolderId, long createdByUserId,
        string name, string normalizedName, ContentLifecycleStatus status, long? trashOperationId, long version,
        DateTimeOffset createdAt, DateTimeOffset updatedAt, DateTimeOffset? trashedAt, DateTimeOffset? purgedAt)
    {
        if (id > 0 && parentFolderId == id)
        {
            throw new ArgumentException("A folder cannot be its own parent.", nameof(parentFolderId));
        }

        return new Folder(DirectoryEntry.Reconstitute(
            id, publicId, spaceId, mountId, parentFolderId, createdByUserId, name, normalizedName, status,
            trashOperationId, version, createdAt, updatedAt, trashedAt, purgedAt, ErrorCodes.Folder.InvalidStatus));
    }

    public Result Rename(string? name, DateTimeOffset now, ContentLocation location = default) =>
        ChangeMetadata(() => _entry.Rename(name, now), location, now);

    public Result MoveTo(long? parentFolderId, DateTimeOffset now, ContentLocation location = default) =>
        Id > 0 && parentFolderId == Id
            ? Result.Fail(new ContentError(ErrorCodes.Folder.Cycle, "A folder cannot be its own parent."))
            : ChangeMetadata(() => _entry.MoveTo(parentFolderId, now), location, now);

    public Result UpdateNameAndParent(string? name, long? parentFolderId, DateTimeOffset now,
        ContentLocation location = default) =>
        Id > 0 && parentFolderId == Id
            ? Result.Fail(new ContentError(ErrorCodes.Folder.Cycle, "A folder cannot be its own parent."))
            : ChangeMetadata(() => _entry.UpdateNameAndParent(name, parentFolderId, now), location, now);

    private Result ChangeMetadata(Func<Result> change, ContentLocation location, DateTimeOffset now)
    {
        var oldName = Name;
        var oldParent = ParentFolderId;
        var result = change();
        if (result.IsSuccess)
        {
            if (oldName != Name)
            {
                Raise(new FolderRenamed(PublicId, Version, location.SpacePublicId, location.MountPublicId, now));
            }
            if (oldParent != ParentFolderId)
            {
                Raise(new FolderMoved(PublicId, Version, location.SpacePublicId, location.MountPublicId, now));
            }
        }
        return result;
    }

    public Result BeginTrash(long operationId, DateTimeOffset now) => _entry.BeginTrash(operationId, now);

    public Result MarkTrashed(DateTimeOffset now) => _entry.MarkTrashed(now);

    /// <summary>루트의 복원 위치와 이름을 먼저 반영하고 원래 TRASH 작업 참조를 보존한다.</summary>
    public Result BeginRestore(long? parentFolderId, string? name, DateTimeOffset now) =>
        Id > 0 && parentFolderId == Id
            ? Result.Fail(new ContentError(ErrorCodes.Folder.Cycle, "A folder cannot be its own parent."))
            : _entry.BeginRestore(parentFolderId, name, now);

    public Result MarkRestored(DateTimeOffset now) => _entry.MarkRestored(now);

    public Result Restore(long? parentFolderId, string? name, DateTimeOffset now) =>
        Id > 0 && parentFolderId == Id
            ? Result.Fail(new ContentError(ErrorCodes.Folder.Cycle, "A folder cannot be its own parent."))
            : _entry.Restore(parentFolderId, name, now);

    public Result BeginPurge(long operationId, DateTimeOffset now) => _entry.BeginPurge(operationId, now);

    public Result MarkPurged(DateTimeOffset now) => _entry.MarkPurged(now);
}
