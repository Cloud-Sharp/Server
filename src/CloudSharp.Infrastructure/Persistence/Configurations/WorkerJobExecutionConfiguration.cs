using CloudSharp.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CloudSharp.Infrastructure.Persistence.Configurations;

public sealed class WorkerJobExecutionConfiguration : IEntityTypeConfiguration<WorkerJobExecutionEntity>
{
    public void Configure(EntityTypeBuilder<WorkerJobExecutionEntity> b)
    {
        b.ToTable("worker_job_executions", table =>
        {
            table.HasCheckConstraint("ck_worker_job_executions_identity",
                "job_version > 0 AND attempt > 0 AND btrim(consumer_group) <> '' AND btrim(job_type) <> ''");
            table.HasCheckConstraint("ck_worker_job_executions_lease",
                "(status = 'PROCESSING') = (lease_expires_at IS NOT NULL)");
            table.HasCheckConstraint("ck_worker_job_executions_state", """
                (status = 'PROCESSING') = (completed_at IS NULL)
                AND (status = 'DEAD') = (dlq_message_id IS NOT NULL)
                AND (status IN ('FAILED','DEAD')) = (failure_id IS NOT NULL)
                AND (failure_id IS NULL) = (last_error_code IS NULL)
                """);
        });
        b.HasKey(j => j.Id);
        b.Property(j => j.Id).HasColumnName("id").ValueGeneratedOnAdd();
        b.Property(j => j.JobId).HasColumnName("job_id");
        b.Property(j => j.SourceEventId).HasColumnName("source_event_id");
        b.Property(j => j.ConsumerGroup).HasColumnName("consumer_group").HasMaxLength(100);
        b.Property(j => j.SourceStreamId).HasColumnName("source_stream_id").HasMaxLength(100);
        b.Property(j => j.JobType).HasColumnName("job_type").HasMaxLength(150);
        b.Property(j => j.JobVersion).HasColumnName("job_version").HasDefaultValue(1);
        b.Property(j => j.Status).HasColumnName("status").HasColumnType("worker_execution_status_t")
            .HasDefaultValue(WorkerExecutionStatus.Processing).IsConcurrencyToken();
        b.Property(j => j.ConsumerName).HasColumnName("consumer_name").HasMaxLength(100);
        b.Property(j => j.Attempt).HasColumnName("attempt").HasDefaultValue(1).IsConcurrencyToken();
        b.Property(j => j.FailureId).HasColumnName("failure_id").IsConcurrencyToken();
        b.Property(j => j.DlqMessageId).HasColumnName("dlq_message_id").HasMaxLength(100);
        b.Property(j => j.ResultJson).HasColumnName("result_json").HasColumnType("jsonb");
        b.Property(j => j.LastErrorCode).HasColumnName("last_error_code").HasMaxLength(100);
        b.Property(j => j.StartedAt).HasColumnName("started_at");
        b.Property(j => j.HeartbeatAt).HasColumnName("heartbeat_at");
        b.Property(j => j.LeaseExpiresAt).HasColumnName("lease_expires_at");
        b.Property(j => j.CompletedAt).HasColumnName("completed_at");
        b.HasIndex(j => j.JobId).IsUnique();
        b.HasIndex(j => new { j.SourceEventId, j.ConsumerGroup }).IsUnique();
        b.HasIndex(j => j.FailureId).IsUnique().HasFilter("failure_id IS NOT NULL");
        b.HasIndex(j => new { j.LeaseExpiresAt, j.Id }).HasFilter("status = 'PROCESSING'");
        b.HasIndex(j => new { j.ConsumerGroup, j.CompletedAt, j.Id }).HasFilter("status IN ('FAILED','DEAD')");
        b.HasIndex(j => new { j.Status, j.CompletedAt });
    }
}
