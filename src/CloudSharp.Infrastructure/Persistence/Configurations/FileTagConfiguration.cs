using CloudSharp.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CloudSharp.Infrastructure.Persistence.Configurations;

public sealed class FileTagConfiguration : IEntityTypeConfiguration<FileTagEntity>
{
    public void Configure(EntityTypeBuilder<FileTagEntity> builder)
    {
        builder.ToTable("file_tags");

        builder.HasKey(link => link.Id).HasName("pk_file_tags");
        builder.Property(link => link.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        builder.Property(link => link.SpaceId).HasColumnName("space_id");
        builder.Property(link => link.MountId).HasColumnName("mount_id");
        builder.Property(link => link.FileId).HasColumnName("file_id");
        builder.Property(link => link.TagId).HasColumnName("tag_id");
        builder.Property(link => link.CreatedByUserId).HasColumnName("created_by_user_id");
        builder.Property(link => link.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
        builder.Property(link => link.DeletedAt).HasColumnName("deleted_at").HasColumnType("timestamptz");

        builder.HasOne<MountEntity>()
            .WithMany()
            .HasForeignKey(link => new { link.MountId, link.SpaceId })
            .HasPrincipalKey(mount => new { mount.Id, mount.SpaceId })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_file_tags_mount");
        builder.HasOne<FileEntity>()
            .WithMany()
            .HasForeignKey(link => new { link.FileId, link.MountId })
            .HasPrincipalKey(file => new { file.Id, file.MountId })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_file_tags_file");
        builder.HasOne<TagEntity>()
            .WithMany()
            .HasForeignKey(link => new { link.TagId, link.SpaceId })
            .HasPrincipalKey(tag => new { tag.Id, tag.SpaceId })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_file_tags_tag");
        builder.HasOne<UserEntity>()
            .WithMany()
            .HasForeignKey(link => link.CreatedByUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_file_tags_created_by");

        builder.HasIndex(link => new { link.FileId, link.TagId })
            .IsUnique()
            .HasFilter("deleted_at IS NULL")
            .HasDatabaseName("ux_file_tags_file_tag_live");
        builder.HasIndex(link => new { link.TagId, link.MountId, link.FileId })
            .HasFilter("deleted_at IS NULL")
            .HasDatabaseName("idx_file_tags_tag_mount_file");
    }
}
