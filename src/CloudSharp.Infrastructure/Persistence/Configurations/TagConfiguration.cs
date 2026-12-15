using CloudSharp.Core.Domain.Tags;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CloudSharp.Infrastructure.Persistence.Configurations;

public sealed class TagConfiguration : IEntityTypeConfiguration<TagEntity>
{
    public void Configure(EntityTypeBuilder<TagEntity> builder)
    {
        builder.ToTable("tags", table =>
        {
            table.HasCheckConstraint("chk_tags_name_not_blank", "btrim(name) <> '' AND btrim(normalized_name) <> ''");
            table.HasCheckConstraint("chk_tags_color", "color ~ '^#[0-9A-Fa-f]{6}$'");
            table.HasCheckConstraint("chk_tags_version_positive", "version > 0");
            table.HasCheckConstraint("chk_tags_deleted_at", "(status = 'DELETED') = (deleted_at IS NOT NULL)");
        });

        builder.HasKey(tag => tag.Id).HasName("pk_tags");
        builder.HasAlternateKey(tag => new { tag.Id, tag.SpaceId }).HasName("ak_tags_id_space");
        builder.Property(tag => tag.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        builder.Property(tag => tag.PublicId).HasColumnName("public_id");
        builder.Property(tag => tag.SpaceId).HasColumnName("space_id");
        builder.Property(tag => tag.Name).HasColumnName("name").HasMaxLength(30).IsRequired();
        builder.Property(tag => tag.NormalizedName).HasColumnName("normalized_name").HasMaxLength(30).IsRequired();
        builder.Property(tag => tag.Color).HasColumnName("color").HasMaxLength(7).IsFixedLength().IsRequired();
        builder.Property(tag => tag.Status)
            .HasColumnName("status")
            .HasColumnType(PersistenceServiceCollectionExtensions.TagStatusEnumName)
            .HasDefaultValue(TagStatus.Active)
            .ValueGeneratedNever();
        builder.Property(tag => tag.CreatedByUserId).HasColumnName("created_by_user_id");
        builder.Property(tag => tag.AutoTagKey).HasColumnName("auto_tag_key").HasMaxLength(64);
        builder.Property(tag => tag.Version)
            .HasColumnName("version")
            .HasDefaultValue(1L)
            .IsConcurrencyToken()
            .ValueGeneratedNever();
        builder.Property(tag => tag.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
        builder.Property(tag => tag.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz");
        builder.Property(tag => tag.DeletedAt).HasColumnName("deleted_at").HasColumnType("timestamptz");

        builder.HasOne<SpaceEntity>()
            .WithMany()
            .HasForeignKey(tag => tag.SpaceId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_tags_space");
        builder.HasOne<UserEntity>()
            .WithMany()
            .HasForeignKey(tag => tag.CreatedByUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_tags_created_by");

        builder.HasIndex(tag => tag.PublicId).IsUnique().HasDatabaseName("ux_tags_public_id");
        builder.HasIndex(tag => new { tag.SpaceId, tag.NormalizedName })
            .IsUnique()
            .HasFilter("status = 'ACTIVE'")
            .HasDatabaseName("ux_tags_space_name");
        // 삭제한 태그에 남은 키는 해당 그룹의 자동 태그 생성을 계속 막는다.
        builder.HasIndex(tag => new { tag.SpaceId, tag.AutoTagKey })
            .IsUnique()
            .HasFilter("auto_tag_key IS NOT NULL")
            .HasDatabaseName("ux_tags_space_auto_tag_key");
        builder.HasIndex(tag => new { tag.SpaceId, tag.Status, tag.NormalizedName })
            .HasDatabaseName("idx_tags_space_status_name");
        builder.HasIndex(tag => new { tag.SpaceId, tag.Status, tag.CreatedAt, tag.PublicId })
            .HasDatabaseName("idx_tags_space_status_created");
        builder.HasIndex(tag => tag.DeletedAt)
            .HasFilter("status = 'DELETED'")
            .HasDatabaseName("idx_tags_deleted_at");
    }
}
