using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Abstractions.Persistence.Trash;
using CloudSharp.Core.Common.Actors;
using CloudSharp.Core.Domain.Memberships;
using CloudSharp.Core.Domain.TrashOperations;
using CloudSharp.Core.Domain.Users;
using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.Tests.UseCases.Folders;
using CloudSharp.Core.UseCases.Contents.Dtos;
using CloudSharp.Core.UseCases.Trash;
using static CloudSharp.Core.Tests.TestSupport.Builders.TestMountReadSnapshots;

namespace CloudSharp.Core.Tests.UseCases.Trash;

internal static class TrashTestData
{
    public const long ExistingOperationId = 900;
    public const long NewOperationId = 901;
    public static readonly TimeSpan RetentionPeriod = TimeSpan.FromDays(30);

    public static AuthorizedAdminContext Admin() => new(CurrentActor.ForSession(
        70, PublicId(40_070), SystemRole.SystemAdmin, PublicId(900_070)));

    public static AuthorizedSpaceContext SpaceContext(bool canManageOperations = false)
    {
        var actor = Actor();
        var permissions = canManageOperations
            ? new[] { SpacePermission.SpaceView, SpacePermission.OperationsManage }
            : new[] { SpacePermission.SpaceView };
        var snapshot = Member(actor, roles: [Role(10_000 + actor.UserId, permissions: permissions)]);
        return SessionSpaceAuthorizationPolicy.Evaluate(
            new SpaceAuthorizationQuery(actor, snapshot.Space.PublicId, [], [snapshot.Space.Status]), snapshot).Value;
    }

    public static TrashTarget Target(FolderReadSnapshot snapshot) =>
        new(ContentEntryType.Folder, snapshot.Folder.PublicId);

    public static TrashTarget Target(FileReadSnapshot snapshot) =>
        new(ContentEntryType.File, snapshot.File.PublicId);

    public static TrashOperationSnapshot Operation(
        TrashTarget target,
        long targetEntryId,
        TrashOperationType type = TrashOperationType.Trash,
        TrashOperationStatus status = TrashOperationStatus.Pending,
        long id = ExistingOperationId,
        long? requestedByUserId = ActorUserId) =>
        new(id, PublicId(700_000 + id), SpaceId, FolderTestData.MountId, requestedByUserId,
            type, targetEntryId, target, status, 0, status == TrashOperationStatus.Pending ? 0 : 1,
            null, Now.AddHours(-1), Now.AddMinutes(-10))
        {
            StartedAt = status == TrashOperationStatus.Pending ? null : Now.AddMinutes(-20),
            CompletedAt = status is TrashOperationStatus.Failed or TrashOperationStatus.Completed ? Now.AddMinutes(-10) : null,
            WorkerId = status == TrashOperationStatus.Processing ? "active-worker" : null,
            LeaseExpiresAt = status == TrashOperationStatus.Processing ? Now.AddMinutes(1) : null,
        };
}
