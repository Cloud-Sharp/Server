using CloudSharp.Core.Domain.Tags;

namespace CloudSharp.Infrastructure.Persistence.Entities;

/// <summary>파일과 같은 Space의 태그를 연결한다. 자동으로 붙인 연결은 생성자가 없다.</summary>
public sealed class FileTagEntity
{
    public long Id { get; set; }
    public long SpaceId { get; set; }
    public long MountId { get; set; }
    public long FileId { get; set; }
    public long TagId { get; set; }
    public long? CreatedByUserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }

    public FileTag ToDomain() =>
        FileTag.Reconstitute(
            id: Id,
            spaceId: SpaceId,
            mountId: MountId,
            fileId: FileId,
            tagId: TagId,
            createdByUserId: CreatedByUserId,
            createdAt: CreatedAt,
            deletedAt: DeletedAt);

    public static FileTagEntity FromDomain(FileTag link)
    {
        ArgumentNullException.ThrowIfNull(link);

        var entity = new FileTagEntity { Id = link.Id };
        entity.UpdateFrom(link);
        return entity;
    }

    public void UpdateFrom(FileTag link)
    {
        ArgumentNullException.ThrowIfNull(link);

        SpaceId = link.SpaceId;
        MountId = link.MountId;
        FileId = link.FileId;
        TagId = link.TagId;
        CreatedByUserId = link.CreatedByUserId;
        CreatedAt = link.CreatedAt;
        DeletedAt = link.DeletedAt;
    }
}
