using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CloudSharp.Infrastructure.Persistence.Configurations;

public sealed class DirectoryEntryConfiguration : IEntityTypeConfiguration<DirectoryEntryEntity>
{
    private const string LiveEntryFilter = "lifecycle_status IN ('ACTIVE', 'TRASHING', 'RESTORING')";

    public void Configure(EntityTypeBuilder<DirectoryEntryEntity> builder)
    {
        builder.ToTable("directory_entries", table =>
        {
            table.HasCheckConstraint("chk_entries_name_not_blank", "btrim(name) <> '' AND btrim(normalized_name) <> ''");
            table.HasCheckConstraint("chk_entries_version_positive", "version > 0");
            table.HasCheckConstraint("chk_entries_lifecycle_timestamps", """
                (lifecycle_status IN ('TRASHED', 'RESTORING', 'PURGING', 'PURGED')) = (trashed_at IS NOT NULL)
                AND (lifecycle_status = 'PURGED') = (purged_at IS NOT NULL)
                """);
        });

        builder.HasKey(entry => entry.Id).HasName("pk_directory_entries");
        builder.HasAlternateKey(entry => new { entry.Id, entry.MountId }).HasName("ux_entries_id_mount");
        builder.Property(entry => entry.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        builder.Property(entry => entry.PublicId).HasColumnName("public_id");
        builder.Property(entry => entry.SpaceId).HasColumnName("space_id");
        builder.Property(entry => entry.MountId).HasColumnName("mount_id");
        builder.Property(entry => entry.ParentFolderId).HasColumnName("parent_folder_id");
        builder.Property(entry => entry.EntryType)
            .HasColumnName("entry_type")
            .HasColumnType(PersistenceServiceCollectionExtensions.DirectoryEntryTypeEnumName);
        builder.Property(entry => entry.Name).HasColumnName("name").HasMaxLength(255).IsRequired();
        builder.Property(entry => entry.NormalizedName).HasColumnName("normalized_name").HasMaxLength(255).IsRequired();
        builder.Property(entry => entry.Status)
            .HasColumnName("lifecycle_status")
            .HasColumnType(PersistenceServiceCollectionExtensions.ContentLifecycleStatusEnumName)
            .HasDefaultValue(ContentLifecycleStatus.Active)
            .ValueGeneratedNever();
        builder.Property(entry => entry.CreatedByUserId).HasColumnName("created_by_user_id");
        builder.Property(entry => entry.TrashOperationId).HasColumnName("trash_operation_id");
        builder.Property(entry => entry.Version)
            .HasColumnName("version")
            .HasDefaultValue(1L)
            .IsConcurrencyToken()
            .ValueGeneratedNever();
        builder.Property(entry => entry.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
        builder.Property(entry => entry.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz");
        builder.Property(entry => entry.TrashedAt).HasColumnName("trashed_at").HasColumnType("timestamptz");
        builder.Property(entry => entry.PurgedAt).HasColumnName("purged_at").HasColumnType("timestamptz");

        builder.HasOne<MountEntity>()
            .WithMany()
            .HasForeignKey(entry => new { entry.MountId, entry.SpaceId })
            .HasPrincipalKey(mount => new { mount.Id, mount.SpaceId })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_entries_mount");
        builder.HasOne<FolderEntity>()
            .WithMany()
            .HasForeignKey(entry => new { entry.ParentFolderId, entry.MountId })
            .HasPrincipalKey(folder => new { folder.Id, folder.MountId })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_entries_parent_folder");
        builder.HasOne<UserEntity>()
            .WithMany()
            .HasForeignKey(entry => entry.CreatedByUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_entries_created_by");
        builder.HasOne<TrashOperationEntity>()
            .WithMany()
            .HasForeignKey(entry => new { entry.TrashOperationId, entry.MountId })
            .HasPrincipalKey(operation => new { operation.Id, operation.MountId })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_entries_trash_operation");

        builder.HasIndex(entry => entry.PublicId).IsUnique().HasDatabaseName("ux_directory_entries_public_id");
        builder.HasIndex(entry => new { entry.MountId, entry.ParentFolderId, entry.NormalizedName })
            .IsUnique()
            .AreNullsDistinct(false)
            .HasFilter(LiveEntryFilter)
            .HasDatabaseName("ux_entries_parent_name_live");
        builder.HasIndex(entry => new { entry.MountId, entry.ParentFolderId, entry.EntryType, entry.NormalizedName })
            .HasFilter(LiveEntryFilter)
            .HasDatabaseName("idx_entries_mount_parent_live");
        builder.HasIndex(entry => new { entry.MountId, entry.ParentFolderId, entry.EntryType, entry.UpdatedAt, entry.PublicId })
            .HasFilter(LiveEntryFilter)
            .HasDatabaseName("idx_entries_mount_parent_updated");
        builder.HasIndex(entry => new { entry.MountId, entry.Status, entry.Id })
            .HasDatabaseName("idx_entries_mount_status");
        builder.HasIndex(entry => new { entry.SpaceId, entry.Status, entry.Id })
            .HasDatabaseName("idx_entries_space_status");
        builder.HasIndex(entry => new { entry.MountId, entry.ParentFolderId, entry.Status, entry.Id })
            .HasDatabaseName("idx_entries_parent_status");
        builder.HasIndex(entry => new { entry.MountId, entry.ParentFolderId, entry.Id })
            .IncludeProperties(entry => entry.Status)
            .HasFilter("entry_type = 'FOLDER'")
            .HasDatabaseName("idx_entries_child_folders");
        builder.HasIndex(entry => new { entry.CreatedByUserId, entry.CreatedAt })
            .IsDescending(false, true)
            .HasDatabaseName("idx_entries_created_by");
        builder.HasIndex(entry => new { entry.TrashOperationId, entry.MountId })
            .HasFilter("trash_operation_id IS NOT NULL")
            .HasDatabaseName("idx_entries_trash_operation");
        builder.HasIndex(entry => new { entry.TrashedAt, entry.Id })
            .HasFilter("lifecycle_status = 'TRASHED'")
            .HasDatabaseName("idx_entries_trashed_at");
        builder.HasIndex(entry => entry.PurgedAt)
            .HasFilter("lifecycle_status = 'PURGED'")
            .HasDatabaseName("idx_entries_purged_at");
    }
}
