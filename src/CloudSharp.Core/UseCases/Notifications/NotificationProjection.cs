using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Messaging;
using FluentResults;

namespace CloudSharp.Core.UseCases.Notifications;

public enum Audience
{
    Individuals,
    SystemAdmins,
    SpaceAndSystemAdmins,
    SpaceMembers,
}

public sealed record NotificationPlan(string Type, Audience Audience, params Guid[] Users);

public sealed record InboxItem(long Position, Guid PublicId, string Type);

public interface INotificationStore
{
    Task<Result<bool>> ContainsAsync(
        long userId, long position, DateTimeOffset now, CancellationToken cancellationToken);

    Task<Result> StageAsync(
        StreamEvent source, NotificationPlan plan, DateTimeOffset now, CancellationToken cancellationToken);

    Task<Result<IReadOnlyList<InboxItem>>> ReadAfterAsync(
        long userId, long position, DateTimeOffset now, int limit, CancellationToken cancellationToken);
}

/// <summary>알림 그룹이 저장할 유형과 수신자 조건을 결정한다.</summary>
public static class NotificationProjection
{
    public static NotificationPlan? Plan(StreamEvent message)
    {
        if (!EventCatalog.Routes.TryGetValue(message.EventType, out var route)
            || route.Group != Consumers.Notification)
        {
            return null;
        }

        if (!EventCatalog.IsValid(message, route))
        {
            throw new InvalidDataException("Invalid notification source event.");
        }

        var p = message.Payload;
        return message.EventType switch
        {
            "FileMalwareDetected" => new("FILE_MALWARE_DETECTED", Audience.SpaceAndSystemAdmins, p.UploaderPublicId!.Value),
            "FileMalwareReleased" => new("FILE_MALWARE_RELEASED", Audience.Individuals, p.UploaderPublicId!.Value),
            "FileScanFailed" => new("FILE_SCAN_FAILED", Audience.SystemAdmins),
            "TreePurged" => p.RequesterPublicId is { } requester
                ? new("TREE_PURGED", Audience.Individuals, requester) : null,
            "TrashOperationFailed" => p.ErrorCode == ErrorCodes.Trash.RetryExhausted && p.RequesterPublicId is { } user
                ? new("TRASH_OPERATION_FAILED", Audience.Individuals, user) : null,
            "SpaceMemberRolesReplaced" => new("SPACE_MEMBER_ROLES_REPLACED", Audience.Individuals, p.UserPublicId!.Value),
            "SpaceMemberSuspended" => new("SPACE_MEMBER_SUSPENDED", Audience.Individuals, p.UserPublicId!.Value),
            "SpaceOwnershipTransferred" => new("SPACE_OWNERSHIP_TRANSFERRED", Audience.Individuals,
                p.PreviousOwnerPublicId!.Value, p.NewOwnerPublicId!.Value),
            "SpaceDeletionStarted" => new("SPACE_DELETION_STARTED", Audience.SpaceMembers),
            "SpaceInviteAccepted" => new("SPACE_INVITE_ACCEPTED", Audience.Individuals, p.InviterPublicId!.Value),
            _ => throw new InvalidOperationException("Notification handler missing."),
        };
    }
}
