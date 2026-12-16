using CloudSharp.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CloudSharp.Infrastructure.Persistence.Configurations;

public sealed class NotificationConfiguration : IEntityTypeConfiguration<NotificationEntity>
{
    public void Configure(EntityTypeBuilder<NotificationEntity> builder)
    {
        builder.ToTable("notifications", table =>
        {
            table.HasCheckConstraint("ck_notifications_type", "btrim(type) <> ''");
            table.HasCheckConstraint("ck_notifications_payload_version", "payload_version > 0");
            table.HasCheckConstraint("ck_notifications_expiry", "expires_at IS NULL OR expires_at > created_at");
        });
        builder.HasKey(n => n.Id);
        builder.Property(n => n.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(n => n.PublicId).HasColumnName("public_id");
        builder.Property(n => n.RecipientUserId).HasColumnName("recipient_user_id");
        builder.Property(n => n.SourceEventId).HasColumnName("source_event_id");
        builder.Property(n => n.Type).HasColumnName("type").HasMaxLength(100);
        builder.Property(n => n.PayloadVersion).HasColumnName("payload_version").HasDefaultValue(1);
        builder.Property(n => n.PayloadJson).HasColumnName("payload_json").HasColumnType("jsonb");
        builder.Property(n => n.ActorUserId).HasColumnName("actor_user_id");
        builder.Property(n => n.SpaceId).HasColumnName("space_id");
        builder.Property(n => n.AggregateType).HasColumnName("aggregate_type").HasMaxLength(100);
        builder.Property(n => n.AggregatePublicId).HasColumnName("aggregate_public_id");
        builder.Property(n => n.OccurredAt).HasColumnName("occurred_at");
        builder.Property(n => n.CreatedAt).HasColumnName("created_at");
        builder.Property(n => n.ExpiresAt).HasColumnName("expires_at");
        builder.HasIndex(n => n.PublicId).IsUnique();
        builder.HasIndex(n => new { n.RecipientUserId, n.SourceEventId, n.Type }).IsUnique();
        builder.HasIndex(n => new { n.RecipientUserId, n.Id }).IsDescending(false, true);
        builder.HasIndex(n => new { n.RecipientUserId, n.CreatedAt }).IsDescending(false, true);
        builder.HasIndex(n => new { n.SpaceId, n.Id }).IsDescending(false, true);
        builder.HasIndex(n => n.ExpiresAt).HasFilter("expires_at IS NOT NULL");
        builder.HasOne<UserEntity>().WithMany().HasForeignKey(n => n.RecipientUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<UserEntity>().WithMany().HasForeignKey(n => n.ActorUserId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<SpaceEntity>().WithMany().HasForeignKey(n => n.SpaceId).OnDelete(DeleteBehavior.SetNull);
    }
}
