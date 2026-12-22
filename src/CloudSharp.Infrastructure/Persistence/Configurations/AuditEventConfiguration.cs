using CloudSharp.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CloudSharp.Infrastructure.Persistence.Configurations;

/// <summary>원본이 hard delete된 뒤에도 기록을 보존해야 하므로 User·Space·대상에 외래 키를 두지 않는다.</summary>
public sealed class AuditEventConfiguration : IEntityTypeConfiguration<AuditEventEntity>
{
    public void Configure(EntityTypeBuilder<AuditEventEntity> b)
    {
        b.ToTable("audit_events", table =>
        {
            table.HasCheckConstraint("chk_audit_events_event_type", "btrim(event_type) <> ''");
            table.HasCheckConstraint("chk_audit_events_actor_public_id",
                "actor_type NOT IN ('USER', 'MCP') OR actor_public_id IS NOT NULL");
            table.HasCheckConstraint("chk_audit_events_denied_reason",
                "outcome <> 'DENIED' OR reason_code IS NOT NULL");
        });
        b.HasKey(e => e.Id).HasName("pk_audit_events");
        b.Property(e => e.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        b.Property(e => e.EventId).HasColumnName("event_id");
        b.Property(e => e.SourceEventId).HasColumnName("source_event_id");
        b.Property(e => e.EventType).HasColumnName("event_type").HasMaxLength(150);
        b.Property(e => e.ActorType).HasColumnName("actor_type").HasColumnType("audit_actor_type_t");
        b.Property(e => e.ActorUserId).HasColumnName("actor_user_id");
        b.Property(e => e.ActorPublicId).HasColumnName("actor_public_id");
        b.Property(e => e.SubjectType).HasColumnName("subject_type").HasMaxLength(100);
        b.Property(e => e.SubjectPublicId).HasColumnName("subject_public_id");
        b.Property(e => e.SpaceId).HasColumnName("space_id");
        b.Property(e => e.SpacePublicId).HasColumnName("space_public_id");
        b.Property(e => e.RequestId).HasColumnName("request_id").HasMaxLength(128);
        b.Property(e => e.TraceId).HasColumnName("trace_id").HasMaxLength(64);
        b.Property(e => e.IpAddressHash).HasColumnName("ip_address_hash").HasMaxLength(128);
        b.Property(e => e.UserAgentSummary).HasColumnName("user_agent_summary").HasMaxLength(255);
        b.Property(e => e.Outcome).HasColumnName("outcome").HasColumnType("audit_outcome_t");
        b.Property(e => e.ReasonCode).HasColumnName("reason_code").HasMaxLength(100);
        b.Property(e => e.MetadataJson).HasColumnName("metadata_json").HasColumnType("jsonb").HasDefaultValue("{}");
        b.Property(e => e.OccurredAt).HasColumnName("occurred_at");
        b.Property(e => e.CreatedAt).HasColumnName("created_at");

        b.HasIndex(e => e.EventId).IsUnique()
            .HasDatabaseName("ux_audit_events_event_id");
        b.HasIndex(e => new { e.SourceEventId, e.EventType }).IsUnique()
            .HasFilter("source_event_id IS NOT NULL")
            .HasDatabaseName("ux_audit_events_source_event");
        b.HasIndex(e => new { e.OccurredAt, e.Id }).IsDescending(true, true)
            .HasDatabaseName("idx_audit_events_occurred");
        b.HasIndex(e => new { e.EventType, e.OccurredAt }).IsDescending(false, true)
            .HasDatabaseName("idx_audit_events_type");
        b.HasIndex(e => new { e.ActorPublicId, e.OccurredAt }).IsDescending(false, true)
            .HasFilter("actor_public_id IS NOT NULL")
            .HasDatabaseName("idx_audit_events_actor");
        b.HasIndex(e => new { e.SpacePublicId, e.OccurredAt }).IsDescending(false, true)
            .HasFilter("space_public_id IS NOT NULL")
            .HasDatabaseName("idx_audit_events_space");
        b.HasIndex(e => new { e.SubjectType, e.SubjectPublicId, e.OccurredAt }).IsDescending(false, false, true)
            .HasFilter("subject_public_id IS NOT NULL")
            .HasDatabaseName("idx_audit_events_subject");
        b.HasIndex(e => new { e.Outcome, e.OccurredAt }).IsDescending(false, true)
            .HasDatabaseName("idx_audit_events_outcome");
        b.HasIndex(e => e.RequestId)
            .HasFilter("request_id IS NOT NULL")
            .HasDatabaseName("idx_audit_events_request");
    }
}
