using CloudSharp.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CloudSharp.Infrastructure.Persistence.Configurations;

public sealed class FolderConfiguration : IEntityTypeConfiguration<FolderEntity>
{
    public void Configure(EntityTypeBuilder<FolderEntity> builder)
    {
        builder.ToTable("folders");
        builder.HasKey(folder => folder.Id).HasName("pk_folders");
        builder.HasAlternateKey(folder => new { folder.Id, folder.MountId }).HasName("ak_folders_id_mount");
        builder.Property(folder => folder.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(folder => folder.MountId).HasColumnName("mount_id");

        builder.HasOne(folder => folder.Entry)
            .WithOne()
            .HasForeignKey<FolderEntity>(folder => new { folder.Id, folder.MountId })
            .HasPrincipalKey<DirectoryEntryEntity>(entry => new { entry.Id, entry.MountId })
            .OnDelete(DeleteBehavior.Cascade)
            .HasConstraintName("fk_folders_entry");
    }
}
