using System.Collections.Frozen;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Common.Event;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.Domain.FileAnalyses.Event;
using CloudSharp.Core.Domain.Files.Event;
using CloudSharp.Core.Domain.Folders.Event;
using CloudSharp.Core.Domain.Invites.Event;
using CloudSharp.Core.Domain.Memberships.Event;
using CloudSharp.Core.Domain.Mounts.Event;
using CloudSharp.Core.Domain.ShareLinks.Event;
using CloudSharp.Core.Domain.Spaces.Event;
using CloudSharp.Core.Domain.SystemSettings.Event;
using CloudSharp.Core.Domain.Tags.Event;
using CloudSharp.Core.Domain.TrashOperations.Event;
using CloudSharp.Core.Domain.Workers;

namespace CloudSharp.Core.Messaging;

public static class Consumers
{
    public const string FileAnalysis = "file-analysis";
    public const string MalwareScan = "malware-scan";
    public const string Metadata = "metadata";
    public const string Trash = "trash";
    public const string Notification = "notification";
}

public enum ScreenUpdate
{
    None,
    Contents,
    Scan,
    Analysis,
    Tree,
    Trash,
    Mounts,
    Tags,
    Shares,
    Access,
    MemberAccess,
}

public sealed record EventRoute(string Name, string? AggregateType, string? Group, ScreenUpdate Screen);

public enum JobAssignmentKind
{
    Unidentifiable,
    Uncataloged,
    NoJob,
    Execute,
    Quarantine,
}

public sealed record JobAssignment(
    JobAssignmentKind Kind, string? ConsumerGroup = null, string? ErrorCode = null);

/// <summary>
/// 공개 계약, 소비자와 필드 허용 목록을 한 곳에서 선언한다.
/// 한 업무 이벤트가 Worker 작업과 화면 갱신을 동시에 일으킬 수 있다.
/// </summary>
public static class EventCatalog
{
    private static readonly FrozenDictionary<Type, Func<IDomainEvent, EventHeaders, ScheduledEvent>> Mappings;

    public static IReadOnlyDictionary<string, EventRoute> Routes { get; }

    static EventCatalog()
    {
        var routes = new Dictionary<string, EventRoute>(StringComparer.Ordinal);
        var mappings = new Dictionary<Type, Func<IDomainEvent, EventHeaders, ScheduledEvent>>();

        void Register<T>(
            string name, string? aggregate, string? group, ScreenUpdate screen,
            Func<T, Guid?> subject, Func<T, EventPayload> payload, Func<T, DateTimeOffset>? schedule = null)
            where T : DomainEvent
        {
            if (IsInternal(typeof(T)) || (group is null && screen == ScreenUpdate.None))
            {
                throw new InvalidOperationException($"Invalid public event registration: {name}.");
            }

            var route = new EventRoute(name, aggregate, group, screen);
            routes.Add(name, route);
            mappings.Add(typeof(T), (source, headers) =>
            {
                var e = (T)source;
                var message = new StreamEvent(e.EventId, name, 1, e.OccurredAt, aggregate, subject(e), headers, payload(e));
                var availableAt = schedule?.Invoke(e) ?? e.OccurredAt;
                if (!IsValid(message, route) || availableAt.Offset != TimeSpan.Zero || availableAt < e.OccurredAt)
                {
                    throw new InvalidOperationException($"Invalid public event: {name}.");
                }
                return new ScheduledEvent(message, availableAt);
            });
        }

        Register<FileCreated>("FileCreated", "File", Consumers.FileAnalysis, ScreenUpdate.Contents,
            e => e.FilePublicId, e => new(AggregateVersion: e.Version,
                SpacePublicId: e.SpacePublicId,
                MountPublicId: e.MountPublicId));
        Register<FileRenamed>("FileRenamed", "File", null, ScreenUpdate.Contents,
            e => e.FilePublicId, e => new(AggregateVersion: e.Version,
                SpacePublicId: e.SpacePublicId,
                MountPublicId: e.MountPublicId));
        Register<FileMoved>("FileMoved", "File", null, ScreenUpdate.Contents,
            e => e.FilePublicId, e => new(AggregateVersion: e.Version,
                SpacePublicId: e.SpacePublicId,
                MountPublicId: e.MountPublicId));
        Register<FileTagsChanged>("FileTagsChanged", "File", null, ScreenUpdate.Contents,
            e => e.FilePublicId, e => new(AggregateVersion: e.Version,
                SpacePublicId: e.SpacePublicId,
                MountPublicId: e.MountPublicId));
        Register<FileScanPassed>("FileScanPassed", "File", null, ScreenUpdate.Scan,
            e => e.FilePublicId, e => new(AggregateVersion: e.Version,
                SpacePublicId: e.SpacePublicId,
                MountPublicId: e.MountPublicId));
        Register<FileScanFailed>("FileScanFailed", "File", Consumers.Notification, ScreenUpdate.Scan,
            e => e.FilePublicId, e => new(AggregateVersion: e.Version,
                SpacePublicId: e.SpacePublicId,
                MountPublicId: e.MountPublicId));
        Register<FileMalwareDetected>("FileMalwareDetected", "File", Consumers.Notification, ScreenUpdate.Scan,
            e => e.FilePublicId, e => new(AggregateVersion: e.Version,
                SpacePublicId: e.SpacePublicId,
                MountPublicId: e.MountPublicId,
                UploaderPublicId: e.UploaderPublicId));
        Register<FileMalwareReleased>("FileMalwareReleased", "File", Consumers.Notification, ScreenUpdate.Scan,
            e => e.FilePublicId, e => new(AggregateVersion: e.Version,
                SpacePublicId: e.SpacePublicId,
                MountPublicId: e.MountPublicId,
                UploaderPublicId: e.UploaderPublicId,
                ReleasedAt: e.OccurredAt));
        Register<FolderCreated>("FolderCreated", "Folder", null, ScreenUpdate.Contents,
            e => e.FolderPublicId, e => new(AggregateVersion: e.Version,
                SpacePublicId: e.SpacePublicId,
                MountPublicId: e.MountPublicId));
        Register<FolderRenamed>("FolderRenamed", "Folder", null, ScreenUpdate.Contents,
            e => e.FolderPublicId, e => new(AggregateVersion: e.Version,
                SpacePublicId: e.SpacePublicId,
                MountPublicId: e.MountPublicId));
        Register<FolderMoved>("FolderMoved", "Folder", null, ScreenUpdate.Contents,
            e => e.FolderPublicId, e => new(AggregateVersion: e.Version,
                SpacePublicId: e.SpacePublicId,
                MountPublicId: e.MountPublicId));
        Register<FileAnalysisPlanned>("FileAnalysisPlanned", "FileAnalysis", Consumers.FileAnalysis, ScreenUpdate.None,
            e => e.FileAnalysisPublicId, e => new(AnalysisPublicId: e.FileAnalysisPublicId,
                AnalysisType: AnalysisName(e.AnalysisType)), e => e.AvailableAt);
        Register<FileAnalysisCompleted>("FileAnalysisCompleted", "FileAnalysis", null, ScreenUpdate.Analysis,
            e => e.FileAnalysisPublicId, e => new(AnalysisPublicId: e.FileAnalysisPublicId,
                SpacePublicId: e.SpacePublicId,
                MountPublicId: e.MountPublicId,
                FilePublicId: e.FilePublicId,
                AnalysisType: AnalysisName(e.AnalysisType)));
        Register<FileAnalysisPartiallyCompleted>("FileAnalysisPartiallyCompleted", "FileAnalysis", null, ScreenUpdate.Analysis,
            e => e.FileAnalysisPublicId, e => new(AnalysisPublicId: e.FileAnalysisPublicId,
                SpacePublicId: e.SpacePublicId,
                MountPublicId: e.MountPublicId,
                FilePublicId: e.FilePublicId,
                AnalysisType: AnalysisName(e.AnalysisType),
                ErrorCode: e.ErrorCode));
        Register<FileAnalysisFailed>("FileAnalysisFailed", "FileAnalysis", null, ScreenUpdate.Analysis,
            e => e.FileAnalysisPublicId, e => new(AnalysisPublicId: e.FileAnalysisPublicId,
                SpacePublicId: e.SpacePublicId,
                MountPublicId: e.MountPublicId,
                FilePublicId: e.FilePublicId,
                AnalysisType: AnalysisName(e.AnalysisType),
                ErrorCode: e.ErrorCode));
        Register<TagCreated>("TagCreated", "Tag", null, ScreenUpdate.Tags,
            e => e.TagPublicId, e => new(AggregateVersion: e.Version,
                SpacePublicId: e.SpacePublicId));
        Register<TagUpdated>("TagUpdated", "Tag", null, ScreenUpdate.Tags,
            e => e.TagPublicId, e => new(AggregateVersion: e.Version,
                SpacePublicId: e.SpacePublicId));
        Register<TagDeleted>("TagDeleted", "Tag", null, ScreenUpdate.Tags,
            e => e.TagPublicId, e => new(AggregateVersion: e.Version,
                SpacePublicId: e.SpacePublicId));
        Register<TagsMerged>("TagsMerged", "Tag", null, ScreenUpdate.Tags,
            e => e.SourceTagPublicId, e => new(AggregateVersion: e.Version,
                SpacePublicId: e.SpacePublicId,
                TargetTagPublicId: e.TargetTagPublicId));
        Register<TrashOperationRequested>("TrashOperationRequested", "TrashOperation", Consumers.Trash, ScreenUpdate.None,
            e => e.TrashOperationPublicId, e => new());
        Register<TreeTrashed>("TreeTrashed", "TrashOperation", null, ScreenUpdate.Tree,
            e => e.TrashOperationPublicId, e => new(SpacePublicId: e.SpacePublicId,
                MountPublicId: e.MountPublicId));
        Register<TreeRestored>("TreeRestored", "TrashOperation", null, ScreenUpdate.Tree,
            e => e.TrashOperationPublicId, e => new(SpacePublicId: e.SpacePublicId,
                MountPublicId: e.MountPublicId));
        Register<TreePurged>("TreePurged", "TrashOperation", Consumers.Notification, ScreenUpdate.Tree,
            e => e.TrashOperationPublicId, e => new(SpacePublicId: e.SpacePublicId,
                MountPublicId: e.MountPublicId,
                RequesterPublicId: e.RequesterPublicId));
        Register<TrashOperationFailed>("TrashOperationFailed", "TrashOperation", Consumers.Notification, ScreenUpdate.Trash,
            e => e.TrashOperationPublicId, e => new(SpacePublicId: e.SpacePublicId,
                MountPublicId: e.MountPublicId,
                RequesterPublicId: e.RequesterPublicId,
                ErrorCode: e.ErrorCode));
        Register<MountCreated>("MountCreated", "Mount", null, ScreenUpdate.Mounts,
            e => e.MountPublicId, e => new(AggregateVersion: e.Version,
                SpacePublicId: e.SpacePublicId));
        Register<MountUpdated>("MountUpdated", "Mount", null, ScreenUpdate.Mounts,
            e => e.MountPublicId, e => new(AggregateVersion: e.Version,
                SpacePublicId: e.SpacePublicId));
        Register<MountArchived>("MountArchived", "Mount", null, ScreenUpdate.Mounts,
            e => e.MountPublicId, e => new(AggregateVersion: e.Version,
                SpacePublicId: e.SpacePublicId));
        Register<MountReactivated>("MountReactivated", "Mount", null, ScreenUpdate.Mounts,
            e => e.MountPublicId, e => new(AggregateVersion: e.Version,
                SpacePublicId: e.SpacePublicId));
        Register<MountPermissionsChanged>("MountPermissionsChanged", "Mount", null, ScreenUpdate.Mounts,
            e => e.MountPublicId, e => new(AggregateVersion: e.Version,
                SpacePublicId: e.SpacePublicId));
        Register<ShareLinkCreated>("ShareLinkCreated", "ShareLink", null, ScreenUpdate.Shares,
            e => e.ShareLinkPublicId, e => new(AggregateVersion: e.Version,
                SpacePublicId: e.SpacePublicId,
                MountPublicId: e.MountPublicId));
        Register<ShareLinkUpdated>("ShareLinkUpdated", "ShareLink", null, ScreenUpdate.Shares,
            e => e.ShareLinkPublicId, e => new(AggregateVersion: e.Version,
                SpacePublicId: e.SpacePublicId,
                MountPublicId: e.MountPublicId));
        Register<ShareLinkDisabled>("ShareLinkDisabled", "ShareLink", null, ScreenUpdate.Shares,
            e => e.ShareLinkPublicId, e => new(AggregateVersion: e.Version,
                SpacePublicId: e.SpacePublicId,
                MountPublicId: e.MountPublicId));
        Register<ShareLinkActivated>("ShareLinkActivated", "ShareLink", null, ScreenUpdate.Shares,
            e => e.ShareLinkPublicId, e => new(AggregateVersion: e.Version,
                SpacePublicId: e.SpacePublicId,
                MountPublicId: e.MountPublicId));
        Register<ShareLinkExpired>("ShareLinkExpired", "ShareLink", null, ScreenUpdate.Shares,
            e => e.ShareLinkPublicId, e => new(AggregateVersion: e.Version,
                SpacePublicId: e.SpacePublicId,
                MountPublicId: e.MountPublicId));
        Register<ShareLinkRevoked>("ShareLinkRevoked", "ShareLink", null, ScreenUpdate.Shares,
            e => e.ShareLinkPublicId, e => new(AggregateVersion: e.Version,
                SpacePublicId: e.SpacePublicId,
                MountPublicId: e.MountPublicId,
                Reason: RevocationName(e.Reason)));
        Register<MalwareScanDisabled>("MalwareScanDisabled", null, Consumers.FileAnalysis, ScreenUpdate.None,
            e => null, e => new());
        Register<SpaceArchived>("SpaceArchived", "Space", null, ScreenUpdate.Access,
            e => e.SpacePublicId, e => new(AggregateVersion: e.Version));
        Register<SpaceReactivated>("SpaceReactivated", "Space", null, ScreenUpdate.Access,
            e => e.SpacePublicId, e => new(AggregateVersion: e.Version));
        Register<SpaceDeletionStarted>("SpaceDeletionStarted", "Space", Consumers.Notification, ScreenUpdate.Access,
            e => e.SpacePublicId, e => new(AggregateVersion: e.Version));
        Register<SpaceOwnershipTransferred>("SpaceOwnershipTransferred", "Space", Consumers.Notification, ScreenUpdate.Access,
            e => e.SpacePublicId, e => new(AggregateVersion: e.Version,
                PreviousOwnerPublicId: e.PreviousOwnerPublicId,
                NewOwnerPublicId: e.NewOwnerPublicId));
        Register<SpaceRolePermissionsChanged>("SpaceRolePermissionsChanged", "SpaceRole", null, ScreenUpdate.Access,
            e => e.SpaceRolePublicId, e => new(AggregateVersion: e.Version,
                SpacePublicId: e.SpacePublicId));
        Register<SpaceRoleDeleted>("SpaceRoleDeleted", "SpaceRole", null, ScreenUpdate.Access,
            e => e.SpaceRolePublicId, e => new(AggregateVersion: e.Version,
                SpacePublicId: e.SpacePublicId));
        Register<SpaceMemberJoined>("SpaceMemberJoined", "SpaceMembership", null, ScreenUpdate.MemberAccess,
            e => e.SpaceMembershipPublicId, e => new(AggregateVersion: e.Version,
                SpacePublicId: e.SpacePublicId,
                UserPublicId: e.UserPublicId));
        Register<SpaceMemberActivated>("SpaceMemberActivated", "SpaceMembership", null, ScreenUpdate.MemberAccess,
            e => e.SpaceMembershipPublicId, e => new(AggregateVersion: e.Version,
                SpacePublicId: e.SpacePublicId,
                UserPublicId: e.UserPublicId));
        Register<SpaceMemberLeft>("SpaceMemberLeft", "SpaceMembership", null, ScreenUpdate.MemberAccess,
            e => e.SpaceMembershipPublicId, e => new(AggregateVersion: e.Version,
                SpacePublicId: e.SpacePublicId,
                UserPublicId: e.UserPublicId));
        Register<SpaceMemberRemoved>("SpaceMemberRemoved", "SpaceMembership", null, ScreenUpdate.MemberAccess,
            e => e.SpaceMembershipPublicId, e => new(AggregateVersion: e.Version,
                SpacePublicId: e.SpacePublicId,
                UserPublicId: e.UserPublicId));
        Register<SpaceMemberRolesReplaced>("SpaceMemberRolesReplaced", "SpaceMembership", Consumers.Notification, ScreenUpdate.MemberAccess,
            e => e.SpaceMembershipPublicId, e => new(AggregateVersion: e.Version,
                SpacePublicId: e.SpacePublicId,
                UserPublicId: e.UserPublicId));
        Register<SpaceMemberSuspended>("SpaceMemberSuspended", "SpaceMembership", Consumers.Notification, ScreenUpdate.MemberAccess,
            e => e.SpaceMembershipPublicId, e => new(AggregateVersion: e.Version,
                SpacePublicId: e.SpacePublicId,
                UserPublicId: e.UserPublicId));
        Register<SpaceInviteAccepted>("SpaceInviteAccepted", "SpaceInvite", Consumers.Notification, ScreenUpdate.None,
            e => e.SpaceInvitePublicId, e => new(AggregateVersion: e.Version,
                SpacePublicId: e.SpacePublicId,
                InviterPublicId: e.InviterPublicId));
        Routes = routes.ToFrozenDictionary(StringComparer.Ordinal);
        Mappings = mappings.ToFrozenDictionary();
    }

    public static JobAssignment AssignJob(string? eventType, StreamEvent? message) =>
        AssignJob(message?.EventId, eventType, message);

    public static JobAssignment AssignJob(Guid? eventId, string? eventType, StreamEvent? message)
    {
        if (eventId is not { } id || !JobValidation.IsPublicId(id) || string.IsNullOrWhiteSpace(eventType))
        {
            return new JobAssignment(JobAssignmentKind.Unidentifiable);
        }

        if (!Routes.TryGetValue(eventType, out var route))
        {
            return new JobAssignment(JobAssignmentKind.Uncataloged);
        }

        return AssignJob(route, message?.EventVersion, message?.Payload?.AnalysisType);
    }

    public static JobAssignment AssignJob(EventRoute route, int? version, string? analysisType)
    {
        if (route.Name == "FileAnalysisPlanned")
        {
            if (version != 1)
            {
                return new JobAssignment(JobAssignmentKind.Quarantine, Consumers.FileAnalysis,
                    ErrorCodes.Job.SchemaUnsupported);
            }

            return analysisType switch
            {
                "MALWARE_SCAN" => new JobAssignment(JobAssignmentKind.Execute, Consumers.MalwareScan),
                "METADATA" or "THUMBNAIL" => new JobAssignment(JobAssignmentKind.Execute, Consumers.Metadata),
                _ => new JobAssignment(JobAssignmentKind.Quarantine, Consumers.FileAnalysis,
                    ErrorCodes.Job.SchemaUnsupported),
            };
        }

        return route.Group is { } group
            ? new JobAssignment(JobAssignmentKind.Execute, group)
            : new JobAssignment(JobAssignmentKind.NoJob);
    }

    public static bool IsInternal(Type type) => type.IsDefined(typeof(InternalOnlyAttribute), inherit: false);

    public static bool IsRegistered(Type type) => Mappings.ContainsKey(type);

    /// <summary>명시적으로 제외한 이벤트만 null이다. 미등록 이벤트는 커밋 전에 오류로 처리한다.</summary>
    public static ScheduledEvent? Map(IDomainEvent source, string? correlationId = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (Mappings.TryGetValue(source.GetType(), out var map))
        {
            return map(source, new EventHeaders(correlationId));
        }

        return IsInternal(source.GetType())
            ? null
            : throw new InvalidOperationException($"Unregistered domain event: {source.GetType().Name}.");
    }

    public static bool IsValid(StreamEvent message, EventRoute route)
    {
        static bool Valid(Guid? id) => id.HasValue && id.Value != Guid.Empty;
        var p = message.Payload;
        if (message.EventType != route.Name || message.EventVersion != 1 || message.EventId == Guid.Empty
            || message.OccurredAt == default || message.OccurredAt.Offset != TimeSpan.Zero
            || message.Headers is null || p is null || message.AggregateType != route.AggregateType
            || (route.AggregateType is null ? message.AggregatePublicId.HasValue : !Valid(message.AggregatePublicId))
            || p.RequesterPublicId == Guid.Empty
            || route.AggregateType is not (null or "FileAnalysis" or "TrashOperation")
               && p.AggregateVersion is not > 0)
        {
            return false;
        }

        if (route.Screen is not ScreenUpdate.None && route.AggregateType != "Space" && !Valid(p.SpacePublicId))
        {
            return false;
        }
        if (route.Screen is ScreenUpdate.Contents or ScreenUpdate.Analysis or ScreenUpdate.Scan
            or ScreenUpdate.Tree or ScreenUpdate.Trash or ScreenUpdate.Shares && !Valid(p.MountPublicId))
        {
            return false;
        }

        if (route.AggregateType == "FileAnalysis"
            && (p.AnalysisPublicId != message.AggregatePublicId
                || p.AnalysisType is not ("MALWARE_SCAN" or "METADATA" or "THUMBNAIL")
                || route.Screen == ScreenUpdate.Analysis && !Valid(p.FilePublicId)))
        {
            return false;
        }

        return route.Name switch
        {
            "FileMalwareDetected" => Valid(p.UploaderPublicId),
            "FileMalwareReleased" => Valid(p.UploaderPublicId) && p.ReleasedAt == message.OccurredAt,
            "FileAnalysisFailed" or "FileAnalysisPartiallyCompleted" or "TrashOperationFailed" =>
                !string.IsNullOrWhiteSpace(p.ErrorCode),
            "TagsMerged" => Valid(p.TargetTagPublicId) && p.TargetTagPublicId != message.AggregatePublicId,
            "ShareLinkRevoked" => p.Reason is "DIRECT" or "TARGET_PURGED",
            "SpaceOwnershipTransferred" => Valid(p.PreviousOwnerPublicId) && Valid(p.NewOwnerPublicId),
            "SpaceInviteAccepted" => Valid(p.SpacePublicId) && Valid(p.InviterPublicId),
            _ => route.Screen != ScreenUpdate.MemberAccess || Valid(p.UserPublicId),
        };
    }

    internal static string AnalysisName(FileAnalysisType type) => type switch
    {
        FileAnalysisType.MalwareScan => "MALWARE_SCAN",
        FileAnalysisType.Metadata => "METADATA",
        FileAnalysisType.Thumbnail => "THUMBNAIL",
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    internal static FileAnalysisType? ParseAnalysisType(string? name) => name switch
    {
        "MALWARE_SCAN" => FileAnalysisType.MalwareScan,
        "METADATA" => FileAnalysisType.Metadata,
        "THUMBNAIL" => FileAnalysisType.Thumbnail,
        _ => null,
    };

    private static string RevocationName(ShareLinkRevocationReason reason) => reason switch
    {
        ShareLinkRevocationReason.Direct => "DIRECT",
        ShareLinkRevocationReason.TargetPurged => "TARGET_PURGED",
        _ => throw new ArgumentOutOfRangeException(nameof(reason)),
    };
}
