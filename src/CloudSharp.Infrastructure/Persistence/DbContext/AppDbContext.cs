using CloudSharp.Infrastructure.Persistence.Entities;
using CloudSharp.Infrastructure.Persistence.Transactions;
using Microsoft.EntityFrameworkCore;

namespace CloudSharp.Infrastructure.Persistence.DbContext;

/// <summary>
/// CloudSharp의 PostgreSQL 영속성 모델과 변경 추적 단위를 제공한다.
/// </summary>
public sealed class AppDbContext(DbContextOptions<AppDbContext> options)
    : Microsoft.EntityFrameworkCore.DbContext(options)
{
    private readonly DomainEventCollector _events = new();
    internal DomainEventCollector Events
    {
        get
        {
            // 명시적 Rollback 없이 dispose된 수동 트랜잭션은 다음 작업과 분리한다.
            if (_events.ManualTransaction is { } id && Database.CurrentTransaction?.TransactionId != id)
                _events.Reset();
            return _events;
        }
    }

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) =>
        optionsBuilder.AddInterceptors(OutboxTransactionInterceptor.Instance);

    public DbSet<UserEntity> Users => Set<UserEntity>();
    public DbSet<SpaceEntity> Spaces => Set<SpaceEntity>();
    public DbSet<SpaceRoleEntity> SpaceRoles => Set<SpaceRoleEntity>();
    public DbSet<SpaceMembershipEntity> SpaceMemberships => Set<SpaceMembershipEntity>();
    public DbSet<SpaceMembershipRoleEntity> SpaceMembershipRoles => Set<SpaceMembershipRoleEntity>();
    public DbSet<SpaceInviteEntity> SpaceInvites => Set<SpaceInviteEntity>();
    public DbSet<MountEntity> Mounts => Set<MountEntity>();
    public DbSet<MountRoleGrantEntity> MountRoleGrants => Set<MountRoleGrantEntity>();
    public DbSet<MountUserGrantEntity> MountUserGrants => Set<MountUserGrantEntity>();
    public DbSet<DirectoryEntryEntity> DirectoryEntries => Set<DirectoryEntryEntity>();
    public DbSet<FolderEntity> Folders => Set<FolderEntity>();
    public DbSet<FileEntity> Files => Set<FileEntity>();
    public DbSet<TagEntity> Tags => Set<TagEntity>();
    public DbSet<FileTagEntity> FileTags => Set<FileTagEntity>();
    public DbSet<FileAnalysisEntity> FileAnalyses => Set<FileAnalysisEntity>();
    public DbSet<ShareLinkEntity> ShareLinks => Set<ShareLinkEntity>();
    public DbSet<TrashOperationEntity> TrashOperations => Set<TrashOperationEntity>();
    public DbSet<NotificationEntity> Notifications => Set<NotificationEntity>();
    public DbSet<WorkerJobExecutionEntity> WorkerJobExecutions => Set<WorkerJobExecutionEntity>();
    public DbSet<OutboxEventEntity> OutboxEvents => Set<OutboxEventEntity>();
    public DbSet<AuditEventEntity> AuditEvents => Set<AuditEventEntity>();

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);
    }
}
