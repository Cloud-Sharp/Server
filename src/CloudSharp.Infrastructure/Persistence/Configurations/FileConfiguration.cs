using CloudSharp.Core.Domain.Files;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CloudSharp.Infrastructure.Persistence.Configurations;

public sealed class FileConfiguration : IEntityTypeConfiguration<FileEntity>
{
    public void Configure(EntityTypeBuilder<FileEntity> builder)
    {
        builder.ToTable("files", table =>
        {
            table.HasCheckConstraint("chk_files_size_bytes_non_negative", "size_bytes >= 0");
            table.HasCheckConstraint(
                "chk_files_checksum_sha256_format", "checksum_sha256 IS NULL OR checksum_sha256 ~ '^[0-9a-f]{64}$'");
            table.HasCheckConstraint(
                "chk_files_malware_released_at", "malware_released_at IS NULL OR scan_status = 'MALICIOUS'");
        });

        builder.HasKey(file => file.Id).HasName("pk_files");
        builder.HasAlternateKey(file => new { file.Id, file.MountId }).HasName("ak_files_id_mount");
        builder.Property(file => file.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(file => file.MountId).HasColumnName("mount_id");
        builder.Property(file => file.StorageProvider)
            .HasColumnName("storage_provider")
            .HasMaxLength(30)
            .IsRequired()
            .HasDefaultValue("local")
            .ValueGeneratedNever();
        builder.Property(file => file.StorageObjectKey).HasColumnName("storage_object_key").HasMaxLength(512).IsRequired();
        builder.Property(file => file.SizeBytes).HasColumnName("size_bytes");
        builder.Property(file => file.MimeType).HasColumnName("mime_type").HasMaxLength(255);
        builder.Property(file => file.Sha256Checksum).HasColumnName("checksum_sha256").HasMaxLength(64).IsFixedLength();
        builder.Property(file => file.ScanStatus)
            .HasColumnName("scan_status")
            .HasColumnType(PersistenceServiceCollectionExtensions.FileScanStatusEnumName)
            .HasDefaultValue(FileScanStatus.Pending)
            .ValueGeneratedNever();
        builder.Property(file => file.MalwareReleasedAt).HasColumnName("malware_released_at").HasColumnType("timestamptz");
        builder.Property(file => file.LatestMetadataAnalysisId).HasColumnName("latest_metadata_analysis_id");
        builder.Property(file => file.LatestThumbnailAnalysisId).HasColumnName("latest_thumbnail_analysis_id");

        builder.HasOne(file => file.Entry)
            .WithOne()
            .HasForeignKey<FileEntity>(file => new { file.Id, file.MountId })
            .HasPrincipalKey<DirectoryEntryEntity>(entry => new { entry.Id, entry.MountId })
            .OnDelete(DeleteBehavior.Cascade)
            .HasConstraintName("fk_files_entry");
        builder.HasOne<FileAnalysisEntity>()
            .WithMany()
            .HasForeignKey(file => new { file.LatestMetadataAnalysisId, file.Id })
            .HasPrincipalKey(analysis => new { analysis.Id, analysis.FileId })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_files_latest_metadata_analysis");
        builder.HasOne<FileAnalysisEntity>()
            .WithMany()
            .HasForeignKey(file => new { file.LatestThumbnailAnalysisId, file.Id })
            .HasPrincipalKey(analysis => new { analysis.Id, analysis.FileId })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_files_latest_thumbnail_analysis");

        builder.HasIndex(file => new { file.StorageProvider, file.StorageObjectKey })
            .IsUnique()
            .HasDatabaseName("ux_files_storage_provider_object_key");
        builder.HasIndex(file => file.Sha256Checksum)
            .HasFilter("checksum_sha256 IS NOT NULL")
            .HasDatabaseName("idx_files_checksum_sha256");
        builder.HasIndex(file => new { file.ScanStatus, file.Id }).HasDatabaseName("idx_files_scan_status");
    }
}
