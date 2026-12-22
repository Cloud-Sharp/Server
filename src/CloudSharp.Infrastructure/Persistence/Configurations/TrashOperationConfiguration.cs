using CloudSharp.Core.Domain.TrashOperations;
using CloudSharp.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CloudSharp.Infrastructure.Persistence.Configurations;

public sealed class TrashOperationConfiguration : IEntityTypeConfiguration<TrashOperationEntity>
{
    public void Configure(EntityTypeBuilder<TrashOperationEntity> b)
    {
        b.ToTable("trash_operations", table =>
        {
            table.HasCheckConstraint("chk_trash_operations_target",
                "(target_type = 'FILE' AND file_id IS NOT NULL AND folder_id IS NULL) OR (target_type = 'FOLDER' AND folder_id IS NOT NULL AND file_id IS NULL)");
            table.HasCheckConstraint("chk_trash_operations_progress",
                "processed_count >= 0 AND attempt >= 0 AND (total_count IS NULL OR processed_count <= total_count)");
            table.HasCheckConstraint("chk_trash_operations_lease",
                "status <> 'PROCESSING' OR (worker_id IS NOT NULL AND lease_expires_at IS NOT NULL AND started_at IS NOT NULL)");
            table.HasCheckConstraint("chk_trash_operations_completed",
                "status NOT IN ('COMPLETED', 'FAILED') OR completed_at IS NOT NULL");
        });
        b.HasKey(x => x.Id).HasName("pk_trash_operations");
        b.HasAlternateKey(x => new { x.Id, x.MountId }).HasName("ak_trash_operations_id_mount");
        b.Property(x => x.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        b.Property(x => x.PublicId).HasColumnName("public_id");
        b.Property(x => x.SpaceId).HasColumnName("space_id");
        b.Property(x => x.MountId).HasColumnName("mount_id");
        b.Property(x => x.RequestedByUserId).HasColumnName("requested_by_user_id");
        b.Property(x => x.OperationType).HasColumnName("operation_type").HasColumnType("trash_operation_type_t");
        b.Property(x => x.TargetType).HasColumnName("target_type").HasColumnType("target_type_t");
        b.Property(x => x.FileId).HasColumnName("file_id");
        b.Property(x => x.FolderId).HasColumnName("folder_id");
        b.Property(x => x.Status).HasColumnName("status").HasColumnType("trash_operation_status_t")
            .HasDefaultValue(TrashOperationStatus.Pending).ValueGeneratedNever();
        b.Property(x => x.CursorJson).HasColumnName("cursor_json").HasColumnType("jsonb");
        b.Property(x => x.TotalCount).HasColumnName("total_count");
        b.Property(x => x.ProcessedCount).HasColumnName("processed_count")
            .HasDefaultValue(0L).ValueGeneratedNever();
        b.Property(x => x.Attempt).HasColumnName("attempt")
            .HasDefaultValue(0).ValueGeneratedNever();
        b.Property(x => x.WorkerId).HasColumnName("worker_id").HasMaxLength(100);
        b.Property(x => x.LeaseExpiresAt).HasColumnName("lease_expires_at");
        b.Property(x => x.LastErrorCode).HasColumnName("last_error_code").HasMaxLength(100);
        b.Property(x => x.CreatedAt).HasColumnName("created_at");
        b.Property(x => x.UpdatedAt).HasColumnName("updated_at");
        b.Property(x => x.StartedAt).HasColumnName("started_at");
        b.Property(x => x.CompletedAt).HasColumnName("completed_at");

        b.HasOne<MountEntity>().WithMany().HasForeignKey(x => new { x.MountId, x.SpaceId })
            .HasPrincipalKey(x => new { x.Id, x.SpaceId })
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_trash_operations_mount");
        b.HasOne<FileEntity>().WithMany().HasForeignKey(x => new { x.FileId, x.MountId })
            .HasPrincipalKey(x => new { x.Id, x.MountId })
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_trash_operations_file");
        b.HasOne<FolderEntity>().WithMany().HasForeignKey(x => new { x.FolderId, x.MountId })
            .HasPrincipalKey(x => new { x.Id, x.MountId })
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_trash_operations_folder");
        b.HasOne<UserEntity>().WithMany().HasForeignKey(x => x.RequestedByUserId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_trash_operations_user");

        b.HasIndex(x => x.PublicId).IsUnique()
            .HasDatabaseName("ux_trash_operations_public_id");
        b.HasIndex(x => x.RequestedByUserId)
            .HasDatabaseName("idx_trash_operations_requester");
        b.HasIndex(x => new { x.FileId, x.OperationType }).IsUnique()
            .HasFilter("file_id IS NOT NULL AND status IN ('PENDING', 'PROCESSING')")
            .HasDatabaseName("ux_trash_operations_active_file");
        b.HasIndex(x => new { x.FolderId, x.OperationType }).IsUnique()
            .HasFilter("folder_id IS NOT NULL AND status IN ('PENDING', 'PROCESSING')")
            .HasDatabaseName("ux_trash_operations_active_folder");
        b.HasIndex(x => new { x.Status, x.CreatedAt, x.Id })
            .HasDatabaseName("idx_trash_operations_claim");
        b.HasIndex(x => x.LeaseExpiresAt)
            .HasFilter("status = 'PROCESSING'")
            .HasDatabaseName("idx_trash_operations_lease");
        b.HasIndex(x => new { x.MountId, x.Status, x.CreatedAt }).IsDescending(false, false, true)
            .HasDatabaseName("idx_trash_operations_mount");
        b.HasIndex(x => new { x.MountId, x.SpaceId })
            .HasDatabaseName("idx_trash_operations_fk_mount");
        b.HasIndex(x => new { x.FileId, x.MountId })
            .HasDatabaseName("idx_trash_operations_fk_file");
        b.HasIndex(x => new { x.FolderId, x.MountId })
            .HasDatabaseName("idx_trash_operations_fk_folder");
    }
}
