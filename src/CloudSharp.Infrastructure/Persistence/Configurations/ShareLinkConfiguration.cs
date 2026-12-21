using CloudSharp.Core.Domain.ShareLinks;
using CloudSharp.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CloudSharp.Infrastructure.Persistence.Configurations;

public sealed class ShareLinkConfiguration : IEntityTypeConfiguration<ShareLinkEntity>
{
    public void Configure(EntityTypeBuilder<ShareLinkEntity> b)
    {
        b.ToTable("share_links", table =>
        {
            table.HasCheckConstraint("chk_share_links_target",
                "(target_type = 'FILE' AND file_id IS NOT NULL AND folder_id IS NULL) OR (target_type = 'FOLDER' AND folder_id IS NOT NULL AND file_id IS NULL)");
            table.HasCheckConstraint("chk_share_links_counts",
                "download_attempt_count >= download_completed_count AND download_completed_count >= 0");
            table.HasCheckConstraint("chk_share_links_limit",
                "max_download_count IS NULL OR (max_download_count >= 1 AND download_completed_count <= max_download_count)");
            table.HasCheckConstraint("chk_share_links_version",
                "version > 0");
            table.HasCheckConstraint("chk_share_links_expiry",
                "expires_at IS NULL OR expires_at > created_at");
            table.HasCheckConstraint("chk_share_links_disabled",
                "status <> 'DISABLED' OR disabled_at IS NOT NULL");
            table.HasCheckConstraint("chk_share_links_revoked",
                "status <> 'REVOKED' OR revoked_at IS NOT NULL");
            table.HasCheckConstraint("chk_share_links_expired",
                "status <> 'EXPIRED' OR expires_at IS NOT NULL");
        });
        b.HasKey(x => x.Id).HasName("pk_share_links");
        b.Property(x => x.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        b.Property(x => x.PublicId).HasColumnName("public_id").IsConcurrencyToken();
        b.Property(x => x.SpaceId).HasColumnName("space_id");
        b.Property(x => x.MountId).HasColumnName("mount_id");
        b.Property(x => x.CreatedByUserId).HasColumnName("created_by_user_id");
        b.Property(x => x.TokenHash).HasColumnName("token_hash").HasMaxLength(128);
        b.Property(x => x.Title).HasColumnName("title").HasMaxLength(255);
        b.Property(x => x.PasswordHash).HasColumnName("password_hash").HasMaxLength(512);
        b.Property(x => x.TargetType).HasColumnName("target_type").HasColumnType("target_type_t");
        b.Property(x => x.FileId).HasColumnName("file_id");
        b.Property(x => x.FolderId).HasColumnName("folder_id");
        b.Property(x => x.Status).HasColumnName("status").HasColumnType("share_link_status_t")
            .HasDefaultValue(ShareLinkStatus.Active).ValueGeneratedNever();
        b.Property(x => x.AllowPreview).HasColumnName("allow_preview")
            .HasDefaultValue(true).ValueGeneratedNever();
        b.Property(x => x.AllowDownload).HasColumnName("allow_download")
            .HasDefaultValue(true).ValueGeneratedNever();
        b.Property(x => x.ExpiresAt).HasColumnName("expires_at");
        b.Property(x => x.MaxDownloadCount).HasColumnName("max_download_count");
        b.Property(x => x.DownloadAttemptCount).HasColumnName("download_attempt_count")
            .HasDefaultValue(0L).ValueGeneratedNever();
        b.Property(x => x.DownloadCompletedCount).HasColumnName("download_completed_count")
            .HasDefaultValue(0L).ValueGeneratedNever();
        b.Property(x => x.Version).HasColumnName("version")
            .HasDefaultValue(1L).ValueGeneratedNever().IsConcurrencyToken();
        b.Property(x => x.CreatedAt).HasColumnName("created_at");
        b.Property(x => x.UpdatedAt).HasColumnName("updated_at");
        b.Property(x => x.LastAccessedAt).HasColumnName("last_accessed_at");
        b.Property(x => x.DisabledAt).HasColumnName("disabled_at");
        b.Property(x => x.RevokedAt).HasColumnName("revoked_at");

        b.HasOne<MountEntity>().WithMany().HasForeignKey(x => new { x.MountId, x.SpaceId })
            .HasPrincipalKey(x => new { x.Id, x.SpaceId })
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_share_links_mount");
        b.HasOne<FileEntity>().WithMany().HasForeignKey(x => new { x.FileId, x.MountId })
            .HasPrincipalKey(x => new { x.Id, x.MountId })
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_share_links_file");
        b.HasOne<FolderEntity>().WithMany().HasForeignKey(x => new { x.FolderId, x.MountId })
            .HasPrincipalKey(x => new { x.Id, x.MountId })
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_share_links_folder");
        b.HasOne<UserEntity>().WithMany().HasForeignKey(x => x.CreatedByUserId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_share_links_user");
        b.HasOne<SpaceEntity>().WithMany().HasForeignKey(x => x.SpaceId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_share_links_space");

        b.HasIndex(x => x.PublicId).IsUnique()
            .HasDatabaseName("ux_share_links_public_id");
        b.HasIndex(x => x.TokenHash).IsUnique()
            .HasDatabaseName("ux_share_links_token_hash");
        b.HasIndex(x => x.SpaceId)
            .HasDatabaseName("idx_share_links_space");
        b.HasIndex(x => new { x.MountId, x.Status, x.CreatedAt, x.Id }).IsDescending(false, false, true, true)
            .HasDatabaseName("idx_share_links_listing");
        b.HasIndex(x => new { x.FileId, x.Status })
            .HasFilter("file_id IS NOT NULL")
            .HasDatabaseName("idx_share_links_file");
        b.HasIndex(x => new { x.FolderId, x.Status })
            .HasFilter("folder_id IS NOT NULL")
            .HasDatabaseName("idx_share_links_folder");
        b.HasIndex(x => new { x.Status, x.ExpiresAt })
            .HasFilter("expires_at IS NOT NULL")
            .HasDatabaseName("idx_share_links_expiration");
        b.HasIndex(x => new { x.CreatedByUserId, x.CreatedAt }).IsDescending(false, true)
            .HasDatabaseName("idx_share_links_creator");
        b.HasIndex(x => new { x.MountId, x.SpaceId })
            .HasDatabaseName("idx_share_links_fk_mount");
        b.HasIndex(x => new { x.FileId, x.MountId })
            .HasDatabaseName("idx_share_links_fk_file");
        b.HasIndex(x => new { x.FolderId, x.MountId })
            .HasDatabaseName("idx_share_links_fk_folder");
    }
}
