using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CloudSharp.Infrastructure.Persistence.Configurations;

public sealed class FileAnalysisConfiguration : IEntityTypeConfiguration<FileAnalysisEntity>
{
    public void Configure(EntityTypeBuilder<FileAnalysisEntity> builder)
    {
        builder.ToTable("file_analyses", table =>
        {
            table.HasCheckConstraint("chk_file_analyses_schema_version_positive", "schema_version > 0");
            table.HasCheckConstraint("chk_file_analyses_execution_sequence_positive", "execution_sequence > 0");
            table.HasCheckConstraint("chk_file_analyses_attempt_non_negative", "attempt >= 0");
            table.HasCheckConstraint(
                "chk_file_analyses_processing_started_at", "status <> 'PROCESSING' OR started_at IS NOT NULL");
            table.HasCheckConstraint(
                "chk_file_analyses_completed_result",
                "status NOT IN ('COMPLETED', 'PARTIAL') OR (result_json IS NOT NULL AND completed_at IS NOT NULL)");
            table.HasCheckConstraint(
                "chk_file_analyses_failed_error",
                "status <> 'FAILED' OR (error_code IS NOT NULL AND completed_at IS NOT NULL)");
            table.HasCheckConstraint(
                "chk_file_analyses_pending_timestamps",
                "status <> 'PENDING' OR (started_at IS NULL AND completed_at IS NULL)");
        });

        builder.HasKey(analysis => analysis.Id).HasName("pk_file_analyses");
        builder.HasAlternateKey(analysis => new { analysis.Id, analysis.FileId }).HasName("ak_file_analyses_id_file");
        builder.Property(analysis => analysis.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        builder.Property(analysis => analysis.PublicId).HasColumnName("public_id").IsConcurrencyToken();
        builder.Property(analysis => analysis.FileId).HasColumnName("file_id");
        builder.Property(analysis => analysis.MountId).HasColumnName("mount_id");
        builder.Property(analysis => analysis.AnalysisType)
            .HasColumnName("analysis_type")
            .HasColumnType(PersistenceServiceCollectionExtensions.AnalysisTypeEnumName);
        builder.Property(analysis => analysis.Status)
            .HasColumnName("status")
            .HasColumnType(PersistenceServiceCollectionExtensions.AnalysisStatusEnumName)
            .HasDefaultValue(FileAnalysisStatus.Pending)
            .ValueGeneratedNever().IsConcurrencyToken();
        builder.Property(analysis => analysis.SchemaVersion).HasColumnName("schema_version");
        builder.Property(analysis => analysis.Provider).HasColumnName("provider").HasMaxLength(100);
        builder.Property(analysis => analysis.ModelVersion).HasColumnName("model_version").HasMaxLength(100);
        builder.Property(analysis => analysis.ExecutionSequence)
            .HasColumnName("execution_sequence")
            .HasDefaultValue(1)
            .ValueGeneratedNever();
        builder.Property(analysis => analysis.JobId).HasColumnName("job_id").IsConcurrencyToken();
        builder.Property(analysis => analysis.ResultJson).HasColumnName("result_json").HasColumnType("jsonb");
        builder.Property(analysis => analysis.ErrorCode).HasColumnName("error_code").HasMaxLength(100);
        builder.Property(analysis => analysis.Attempt)
            .HasColumnName("attempt")
            .HasDefaultValue(0)
            .ValueGeneratedNever();
        builder.Property(analysis => analysis.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
        builder.Property(analysis => analysis.StartedAt).HasColumnName("started_at").HasColumnType("timestamptz");
        builder.Property(analysis => analysis.CompletedAt).HasColumnName("completed_at").HasColumnType("timestamptz");

        builder.HasOne<FileEntity>()
            .WithMany()
            .HasForeignKey(analysis => new { analysis.FileId, analysis.MountId })
            .HasPrincipalKey(file => new { file.Id, file.MountId })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_file_analyses_file");

        builder.HasIndex(analysis => analysis.PublicId).IsUnique().HasDatabaseName("ux_file_analyses_public_id");
        // 실행 순서는 schema version이 바뀌어도 이어지므로 버전을 키에 넣지 않는다.
        builder.HasIndex(analysis => new
            {
                analysis.FileId,
                analysis.AnalysisType,
                analysis.ExecutionSequence,
            })
            .IsUnique()
            .HasDatabaseName("ux_file_analyses_execution");
        builder.HasIndex(analysis => analysis.JobId)
            .IsUnique()
            .HasFilter("job_id IS NOT NULL")
            .HasDatabaseName("ux_file_analyses_job_id");
        builder.HasIndex(analysis => new
            {
                analysis.FileId,
                analysis.AnalysisType,
                analysis.Status,
                analysis.ExecutionSequence,
            })
            .IsDescending(false, false, false, true)
            .HasDatabaseName("idx_file_analyses_latest");
        builder.HasIndex(analysis => new { analysis.Status, analysis.CreatedAt, analysis.Id })
            .HasDatabaseName("idx_file_analyses_pending");
        builder.HasIndex(analysis => new { analysis.CreatedAt, analysis.Id })
            .HasFilter("analysis_type = 'MALWARE_SCAN' AND status IN ('PENDING', 'PROCESSING')")
            .HasDatabaseName("idx_file_analyses_waiting_scan");
        // RP-105가 전체 실패를 최근 순으로 읽는다. 큰 Mount의 RP-104도 이 인덱스를 쓴다.
        builder.HasIndex(analysis => new { analysis.CompletedAt, analysis.PublicId })
            .IsDescending()
            .HasFilter("status IN ('FAILED', 'PARTIAL')")
            .HasDatabaseName("idx_file_analyses_failed_admin");
        builder.HasIndex(analysis => new { analysis.MountId, analysis.AnalysisType, analysis.Status })
            .HasDatabaseName("idx_file_analyses_mount_type_status");
    }
}
