using CloudSharp.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CloudSharp.Infrastructure.Persistence.Configurations;

public sealed class OutboxEventConfiguration : IEntityTypeConfiguration<OutboxEventEntity>
{
    public void Configure(EntityTypeBuilder<OutboxEventEntity> b)
    {
        b.ToTable("outbox_events", table =>
        {
            table.HasCheckConstraint("ck_outbox_identity",
                "event_version > 0 AND btrim(event_type) <> '' AND attempts >= 0");
            table.HasCheckConstraint("ck_outbox_lease",
                "status <> 'PROCESSING' OR (locked_by IS NOT NULL AND locked_until IS NOT NULL)");
            table.HasCheckConstraint("ck_outbox_published",
                "status <> 'PUBLISHED' OR (stream_message_id IS NOT NULL AND published_at IS NOT NULL)");
            table.HasCheckConstraint("ck_outbox_dead",
                "status <> 'DEAD' OR last_error_code IS NOT NULL");
        });
        b.HasKey(e => e.Id).HasName("pk_outbox_events");
        b.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
        b.Property(e => e.EventId).HasColumnName("event_id");
        b.Property(e => e.EventType).HasColumnName("event_type").HasMaxLength(150);
        b.Property(e => e.EventVersion).HasColumnName("event_version").HasDefaultValue(1);
        b.Property(e => e.AggregateType).HasColumnName("aggregate_type").HasMaxLength(100);
        b.Property(e => e.AggregateId).HasColumnName("aggregate_id");
        b.Property(e => e.AggregatePublicId).HasColumnName("aggregate_public_id");
        b.Property(e => e.SpaceId).HasColumnName("space_id");
        b.Property(e => e.ActorUserId).HasColumnName("actor_user_id");
        b.Property(e => e.PayloadJson).HasColumnName("payload_json").HasColumnType("jsonb");
        b.Property(e => e.HeadersJson).HasColumnName("headers_json").HasColumnType("jsonb").HasDefaultValue("{}");
        b.Property(e => e.Status).HasColumnName("status").HasColumnType("outbox_status_t").HasDefaultValue(OutboxStatus.Pending);
        b.Property(e => e.Attempts).HasColumnName("attempts").HasDefaultValue(0);
        b.Property(e => e.AvailableAt).HasColumnName("available_at");
        b.Property(e => e.LockedBy).HasColumnName("locked_by").HasMaxLength(100);
        b.Property(e => e.LockedUntil).HasColumnName("locked_until");
        b.Property(e => e.StreamMessageId).HasColumnName("stream_message_id").HasMaxLength(100);
        b.Property(e => e.LastErrorCode).HasColumnName("last_error_code").HasMaxLength(100);
        b.Property(e => e.OccurredAt).HasColumnName("occurred_at");
        b.Property(e => e.CreatedAt).HasColumnName("created_at");
        b.Property(e => e.PublishedAt).HasColumnName("published_at");

        b.HasOne<SpaceEntity>().WithMany().HasForeignKey(e => e.SpaceId)
            .OnDelete(DeleteBehavior.SetNull).HasConstraintName("fk_outbox_space");
        b.HasOne<UserEntity>().WithMany().HasForeignKey(e => e.ActorUserId)
            .OnDelete(DeleteBehavior.SetNull).HasConstraintName("fk_outbox_actor");
        b.HasIndex(e => e.EventId).IsUnique().HasDatabaseName("ux_outbox_event_id");
        b.HasIndex(e => new { e.AvailableAt, e.Id }, "idx_outbox_polling")
            .HasFilter("status = 'PENDING'");
        b.HasIndex(e => new { e.LockedUntil, e.Id }, "idx_outbox_expired_lease")
            .HasFilter("status = 'PROCESSING'");
        b.HasIndex(e => new { e.CreatedAt, e.Id }, "idx_outbox_dead")
            .HasFilter("status = 'DEAD'");
        b.HasIndex(e => new { e.AggregateType, e.AggregateId, e.OccurredAt }, "idx_outbox_aggregate")
            .IsDescending(false, false, true);
        b.HasIndex(e => new { e.EventType, e.AggregatePublicId, e.OccurredAt }, "idx_outbox_recovery")
            .IsDescending(false, false, true).HasFilter("aggregate_public_id IS NOT NULL");
        b.HasIndex(e => new { e.SpaceId, e.OccurredAt }, "idx_outbox_space")
            .IsDescending(false, true).HasFilter("space_id IS NOT NULL");
    }
}
