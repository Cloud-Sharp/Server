using CloudSharp.Core.Domain.Tags;

namespace CloudSharp.Infrastructure.Persistence.Entities;

/// <summary>Space에서 공유하는 태그 정의와 삭제 후에도 보존할 수 있는 자동 태그 키를 저장한다.</summary>
public sealed class TagEntity
{
    public long Id { get; set; }
    public Guid PublicId { get; set; }
    public long SpaceId { get; set; }
    public string Name { get; set; } = null!;
    public string NormalizedName { get; set; } = null!;
    public string Color { get; set; } = null!;
    public TagStatus Status { get; set; }
    public long? CreatedByUserId { get; set; }
    public string? AutoTagKey { get; set; }
    public long Version { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }

    public Tag ToDomain() =>
        Tag.Reconstitute(
            id: Id,
            publicId: PublicId,
            spaceId: SpaceId,
            createdByUserId: CreatedByUserId,
            autoTagKey: AutoTagKey,
            name: Name,
            normalizedName: NormalizedName,
            color: Color,
            status: Status,
            version: Version,
            createdAt: CreatedAt,
            updatedAt: UpdatedAt,
            deletedAt: DeletedAt);

    public static TagEntity FromDomain(Tag tag)
    {
        ArgumentNullException.ThrowIfNull(tag);

        var entity = new TagEntity { Id = tag.Id };
        entity.UpdateFrom(tag);
        return entity;
    }

    public void UpdateFrom(Tag tag)
    {
        ArgumentNullException.ThrowIfNull(tag);

        PublicId = tag.PublicId;
        SpaceId = tag.SpaceId;
        Name = tag.Name;
        NormalizedName = tag.NormalizedName;
        Color = tag.Color;
        Status = tag.Status;
        CreatedByUserId = tag.CreatedByUserId;
        AutoTagKey = tag.AutoTagKey;
        Version = tag.Version;
        CreatedAt = tag.CreatedAt;
        UpdatedAt = tag.UpdatedAt;
        DeletedAt = tag.DeletedAt;
    }
}
