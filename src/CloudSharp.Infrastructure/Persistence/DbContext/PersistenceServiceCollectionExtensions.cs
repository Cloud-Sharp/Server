using CloudSharp.Core.Abstractions.Idempotency;
using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Observability;
using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Abstractions.Persistence.FileAnalyses;
using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Abstractions.Persistence.Invites;
using CloudSharp.Core.Abstractions.Persistence.Memberships;
using CloudSharp.Core.Abstractions.Persistence.Mounts;
using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using CloudSharp.Core.Abstractions.Persistence.Spaces;
using CloudSharp.Core.Abstractions.Persistence.Tags;
using CloudSharp.Core.Abstractions.Persistence.Trash;
using CloudSharp.Core.Abstractions.Persistence.Users;
using CloudSharp.Core.Abstractions.Persistence.Workers;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.Domain.Invites;
using CloudSharp.Core.Domain.Memberships;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.ShareLinks;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.Domain.Tags;
using CloudSharp.Core.Domain.TrashOperations;
using CloudSharp.Core.Domain.Users;
using CloudSharp.Core.UseCases.Trash.Recoveries;
using CloudSharp.Infrastructure.Observability;
using CloudSharp.Infrastructure.Persistence.Entities;
using CloudSharp.Infrastructure.Persistence.Idempotency;
using CloudSharp.Infrastructure.Persistence.Repositories.Contents;
using CloudSharp.Infrastructure.Persistence.Repositories.FileAnalyses;
using CloudSharp.Infrastructure.Persistence.Repositories.Files;
using CloudSharp.Infrastructure.Persistence.Repositories.Folders;
using CloudSharp.Infrastructure.Persistence.Repositories.Invites;
using CloudSharp.Infrastructure.Persistence.Repositories.Memberships;
using CloudSharp.Infrastructure.Persistence.Repositories.ShareLinks;
using CloudSharp.Infrastructure.Persistence.Repositories.Mounts;
using CloudSharp.Infrastructure.Persistence.Repositories.Spaces;
using CloudSharp.Infrastructure.Persistence.Repositories.Trash;
using CloudSharp.Infrastructure.Persistence.Repositories.Tags;
using CloudSharp.Infrastructure.Persistence.Repositories.Users;
using CloudSharp.Infrastructure.Persistence.Repositories.Workers;
using CloudSharp.Infrastructure.Persistence.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace CloudSharp.Infrastructure.Persistence.DbContext;

/// <summary>
/// PostgreSQL 영속성 구성 요소를 DI 컨테이너에 등록한다.
/// </summary>
public static class PersistenceServiceCollectionExtensions
{
    // Stateless translator shared as a singleton so equal connection strings produce
    // equal DbContextOptions and EF reuses its cached internal service provider.
    private static readonly PostgresEnumNameTranslator EnumNameTranslator = new();

    /// <summary>
    /// <c>ConnectionStrings:PostgreSql</c> 연결 문자열을 사용해
    /// <see cref="AppDbContext"/>를 요청 범위로 등록한다.
    /// </summary>
    public static IServiceCollection AddPostgreSqlPersistence(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var connectionString = configuration.GetConnectionString(ConnectionStringName);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                $"Connection string 'ConnectionStrings:{ConnectionStringName}' is required.");
        }

        services.AddDbContext<AppDbContext>(options =>
            options.UseNpgsql(
                connectionString,
                npgsql => npgsql
                    .MigrationsAssembly(typeof(AppDbContext).Assembly.FullName)
                    .MapEnum<SystemRole>(SystemRoleEnumName, nameTranslator: EnumNameTranslator)
                    .MapEnum<UserStatus>(UserStatusEnumName, nameTranslator: EnumNameTranslator)
                    .MapEnum<SpaceStatus>(SpaceStatusEnumName, nameTranslator: EnumNameTranslator)
                    .MapEnum<SpaceMembershipStatus>(MembershipStatusEnumName, nameTranslator: EnumNameTranslator)
                    .MapEnum<SpaceInviteStatus>(InviteStatusEnumName, nameTranslator: EnumNameTranslator)
                    .MapEnum<MountVisibility>(MountVisibilityEnumName, nameTranslator: EnumNameTranslator)
                    .MapEnum<MountStatus>(MountStatusEnumName, nameTranslator: EnumNameTranslator)
                    .MapEnum<DirectoryEntryType>(DirectoryEntryTypeEnumName, nameTranslator: EnumNameTranslator)
                    .MapEnum<ContentLifecycleStatus>(ContentLifecycleStatusEnumName, nameTranslator: EnumNameTranslator)
                    .MapEnum<FileScanStatus>(FileScanStatusEnumName, nameTranslator: EnumNameTranslator)
                    .MapEnum<TagStatus>(TagStatusEnumName, nameTranslator: EnumNameTranslator)
                    .MapEnum<OutboxStatus>("outbox_status_t", nameTranslator: EnumNameTranslator)
                    .MapEnum<AuditActorType>("audit_actor_type_t", nameTranslator: EnumNameTranslator)
                    .MapEnum<AuditOutcome>("audit_outcome_t", nameTranslator: EnumNameTranslator)
                    .MapEnum<WorkerExecutionStatus>("worker_execution_status_t", nameTranslator: EnumNameTranslator)
                    .MapEnum<ContentTargetType>("target_type_t", nameTranslator: EnumNameTranslator)
                    .MapEnum<ShareLinkStatus>("share_link_status_t", nameTranslator: EnumNameTranslator)
                    .MapEnum<TrashOperationType>("trash_operation_type_t", nameTranslator: EnumNameTranslator)
                    .MapEnum<TrashOperationStatus>("trash_operation_status_t", nameTranslator: EnumNameTranslator)
                    .MapEnum<FileAnalysisType>(AnalysisTypeEnumName, nameTranslator: EnumNameTranslator)
                    .MapEnum<FileAnalysisStatus>(AnalysisStatusEnumName, nameTranslator: EnumNameTranslator)));
        services.AddScoped<ITransactionExecutor, EfCoreTransactionExecutor>();
        services.AddScoped<IdempotencyTransactionContext>();
        services.AddScoped<IIdempotencyTransactionContext>(provider =>
            provider.GetRequiredService<IdempotencyTransactionContext>());
        services.AddScoped<IUnitOfWork, EfCoreUnitOfWork>();
        services.AddScoped<IEventCollector>(sp => sp.GetRequiredService<AppDbContext>().Events);
        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<ISpaceRepository, SpaceRepository>();
        services.AddScoped<ISpaceDetailsReader, SpaceDetailsReader>();
        services.AddScoped<ISpaceListCandidateReader, SpaceListCandidateReader>();
        services.AddScoped<ISpaceAuthorizationReader, SpaceAuthorizationReader>();
        services.AddScoped<ISpaceRoleReader, SpaceRoleReader>();
        services.AddScoped<ISpaceMembershipReader, SpaceMembershipReader>();
        services.AddScoped<ISpaceMembershipRepository, SpaceMembershipRepository>();
        services.AddScoped<ISpaceOwnershipMembershipRepository, SpaceOwnershipMembershipRepository>();
        services.AddScoped<ISpaceBootstrapWriter, SpaceBootstrapWriter>();
        services.AddScoped<ISpaceInviteRepository, SpaceInviteRepository>();
        services.AddScoped<ISpaceInviteReader, SpaceInviteReader>();
        services.AddScoped<ISpaceInviteTargetReader, SpaceInviteTargetReader>();
        services.AddScoped<IMountListCandidateReader, MountListCandidateReader>();
        services.AddScoped<IMountCreationGrantTargetReader, MountCreationGrantTargetReader>();
        services.AddScoped<IMountCreationWriter, MountCreationWriter>();
        services.AddScoped<IMountReader, MountReader>();
        services.AddScoped<IMountMutationWriter, MountMutationWriter>();
        services.AddScoped<IMountOverwriteReader, MountOverwriteReader>();
        services.AddScoped<IMountPreviewUserReader, MountPreviewUserReader>();
        services.AddScoped<IContentTreeLock, ContentTreeLock>();
        services.AddScoped<IFolderReader, FolderReader>();
        services.AddScoped<IFolderAncestryReader, FolderAncestryReader>();
        services.AddScoped<IFolderAncestryBatchReader, FolderAncestryBatchReader>();
        services.AddScoped<IFolderHeightReader, FolderHeightReader>();
        services.AddScoped<IContentNameConflictReader, ContentNameConflictReader>();
        services.AddScoped<IContentChildrenReader, ContentChildrenReader>();
        services.AddScoped<IActiveContentChildrenReader, ActiveContentChildrenReader>();
        services.AddScoped<IContentSearchReader, ContentSearchReader>();
        services.AddScoped<IFolderWriter, FolderWriter>();
        services.AddScoped<IFileReader, FileReader>();
        services.AddScoped<IAdminFileReader, AdminFileReader>();
        services.AddScoped<IScanPendingFileReader, ScanPendingFileReader>();
        services.AddScoped<IFileWriter, FileWriter>();
        services.AddScoped<IFileAnnotationReader, FileAnnotationReader>();
        services.AddScoped<IFileAccessReader, FileAccessReader>();
        services.AddScoped<ITagListReader, TagListReader>();
        services.AddScoped<ITagReader, TagReader>();
        services.AddScoped<ITagNameConflictReader, TagNameConflictReader>();
        services.AddScoped<ITagWriter, TagWriter>();
        services.AddScoped<IFileTagReader, FileTagReader>();
        services.AddScoped<IFileTagWriter, FileTagWriter>();
        services.AddScoped<IFileAnalysisAutoTagReader, FileAnalysisAutoTagReader>();
        services.AddScoped<IFileAnalysisWriter, FileAnalysisWriter>();
        services.AddScoped<IFileAnalysisResultPointerWriter, FileAnalysisResultPointerWriter>();
        services.AddScoped<IFileAnalysisReader, FileAnalysisReader>();
        services.AddScoped<IFileAnalysisMaintenanceReader, FileAnalysisReader>();
        services.AddScoped<IFailedFileAnalysisReader, FailedFileAnalysisReader>();
        services.AddScoped<IFileAnalysisAuditWriter, FileAnalysisAuditWriter>();
        services.AddSingleton<IFileAnalysisAuditAlerts, FileAnalysisAuditAlerts>();
        services.AddScoped<IShareLinkReader, ShareLinkReader>();
        services.AddScoped<IShareLinkListReader, ShareLinkListReader>();
        services.AddScoped<IShareLinkAccessReader, ShareLinkAccessReader>();
        services.AddScoped<IShareLinkMaintenanceReader, ShareLinkMaintenanceReader>();
        services.AddScoped<IShareLinkWriter, ShareLinkWriter>();
        services.AddScoped<IShareLinkDownloadCounter, ShareLinkDownloadCounter>();
        services.AddScoped<IShareLinkRevoker, ShareLinkRevoker>();
        services.AddScoped<IShareLinkCleaner, ShareLinkCleaner>();
        services.AddScoped<ITrashOperationWriter, TrashOperationWriter>();
        services.AddScoped<ITrashOperationReader, TrashOperationReader>();
        services.AddScoped<ITrashListReader, TrashListReader>();
        var trashRetentionBatchSize = configuration.GetValue("Workers:TrashRetention:BatchSize", 100);
        if (trashRetentionBatchSize < 1)
            throw new InvalidOperationException("Invalid worker trash retention batch size.");
        services.AddScoped<ITrashRetentionReader>(provider =>
            new TrashRetentionReader(provider.GetRequiredService<AppDbContext>(), trashRetentionBatchSize));
        var trashBatchSize = configuration.GetValue("Workers:Trash:BatchSize", 100);
        if (trashBatchSize < 1) throw new InvalidOperationException("Invalid worker trash batch size.");
        services.AddScoped<ITrashTreeReader>(provider =>
            new TrashTreeReader(provider.GetRequiredService<AppDbContext>(), trashBatchSize));
        var recovery = configuration.GetSection("Workers:TrashRecovery").Get<TrashRecoverySettings>()
            ?? new TrashRecoverySettings();
        if (recovery.MaxAttempts < 1 || recovery.PendingDelay < TimeSpan.Zero
            || recovery.InitialBackoff < TimeSpan.Zero || recovery.MaximumBackoff < recovery.InitialBackoff
            || recovery.Jitter < TimeSpan.Zero)
            throw new InvalidOperationException("Invalid worker trash recovery settings.");
        services.AddSingleton(recovery);
        services.AddScoped<ITrashMaintenanceReader, TrashMaintenanceReader>();
        services.AddScoped<ITrashOperationAuditWriter, TrashOperationAuditWriter>();
        services.AddScoped<IPurgedContentCleaner, PurgedContentCleaner>();
        services.AddScoped<IMalwareScanPolicyReader, MalwareScanPolicyReader>();
        services.AddScoped<IJobExecutionRepository, JobExecutionRepository>();
        services.AddScoped<IJobDeliveryStatusReader, JobDeliveryStatusReader>();
        services.AddScoped<DapperDbSession>();
        services.AddSingleton<IdempotencyRecoverySerializer>();
        services.AddScoped<IIdempotencyStore, PostgresIdempotencyStore>();

        return services;
    }

    internal const string ConnectionStringName = "PostgreSql";

    internal const string SystemRoleEnumName = "system_role_t";
    internal const string UserStatusEnumName = "user_status_t";
    internal const string SpaceStatusEnumName = "space_status_t";
    internal const string MembershipStatusEnumName = "membership_status_t";
    internal const string InviteStatusEnumName = "invite_status_t";
    internal const string MountVisibilityEnumName = "mount_visibility_t";
    internal const string MountStatusEnumName = "mount_status_t";
    internal const string DirectoryEntryTypeEnumName = "directory_entry_type_t";
    internal const string ContentLifecycleStatusEnumName = "content_lifecycle_status_t";
    internal const string FileScanStatusEnumName = "file_scan_status_t";
    internal const string TagStatusEnumName = "tag_status_t";
    internal const string AnalysisTypeEnumName = "analysis_type_t";
    internal const string AnalysisStatusEnumName = "analysis_status_t";
}
