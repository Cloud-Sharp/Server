using CloudSharp.Core.Abstractions.Auth;
using CloudSharp.Core.Abstractions.Persistence.Spaces;
using CloudSharp.Core.Common.Actors;
using CloudSharp.Core.Domain.Common.Event;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.Domain.FileAnalyses.Event;
using CloudSharp.Core.Domain.Memberships;
using CloudSharp.Core.Domain.Memberships.Event;
using CloudSharp.Core.Domain.ShareLinks.Event;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.Domain.TrashOperations.Event;
using CloudSharp.Core.Domain.Users;
using CloudSharp.Core.Messaging;
using CloudSharp.Core.Policies.Authorization;
using FluentResults;
using NUnit.Framework;

namespace CloudSharp.Core.Tests.Messaging;

[TestFixture]
public sealed class RealtimePolicyTests : IMountAuthorizationService, ISpaceAuthorizationReader
{
    private readonly CurrentActor _actor = CurrentActor.ForSession(1, Guid.CreateVersion7(), SystemRole.User, Guid.CreateVersion7());
    private readonly Guid _space = Guid.CreateVersion7();
    private readonly Guid _mount = Guid.CreateVersion7();
    private readonly DateTimeOffset _now = DateTimeOffset.UtcNow;
    private bool _denied;

    [Test]
    public async Task ResolveAsync_ShouldNotifyOnlyRevokedMemberWithoutRequiringOldAccess()
    {
        var removed = new SpaceMemberSuspended(Guid.CreateVersion7(), 4, _space, _actor.UserPublicId, _now);
        Assert.That(await ResolveAsync(removed), Is.EqualTo(new[] { new ScreenSignal("space.access.changed", _space) }));
        Assert.That(await ResolveAsync(removed with { UserPublicId = Guid.CreateVersion7() }), Is.Empty);
    }

    [Test]
    public async Task ResolveAsync_ShouldCheckCurrentPermissionsAndLimitPayloadToVisibleTargets()
    {
        var file = Guid.CreateVersion7();
        var analysis = new FileAnalysisCompleted(Guid.CreateVersion7(), _space, _mount, file, FileAnalysisType.Metadata, _now);
        var tree = new TreePurged(Guid.CreateVersion7(), _space, _mount, null, _now);
        _denied = true;
        Assert.That(await ResolveAsync(analysis), Is.Empty);
        _denied = false;
        Assert.That(await ResolveAsync(analysis), Is.EqualTo(new[] { new ScreenSignal("file.analysis.changed", _space, _mount, file) }));
        Assert.That(await ResolveAsync(tree), Is.EqualTo(new[]
        {
            new ScreenSignal("contents.changed", _space, _mount),
            new ScreenSignal("trash.changed", _space, _mount),
        }));
        Assert.That(await ResolveAsync(new ShareLinkCreated(Guid.CreateVersion7(), 1, _space, _mount, _now)), Is.Empty);
    }

    private Task<IReadOnlyList<ScreenSignal>> ResolveAsync(DomainEvent evt) =>
        new RealtimePolicy(this, this).ResolveAsync(_actor, EventCatalog.Map(evt)!.Message, CancellationToken.None);

    Task<Result<SpaceAuthorizationSnapshot?>> ISpaceAuthorizationReader.ReadAsync(Guid id, long userId, CancellationToken ct)
        => throw new InvalidOperationException("Membership invalidation must use its own target.");

    Task<Result<AuthorizedMountContext>> IMountAuthorizationService.AuthorizeAsync(MountAuthorizationQuery query, CancellationToken ct)
    {
        Assert.That(query.RequiredPermissions, Does.Contain(SpacePermission.FilesRead));
        Assert.That(query.SpacePublicId, Is.EqualTo(_space));
        Assert.That(query.MountPublicId, Is.EqualTo(_mount));
        if (_denied)
        {
            return Task.FromResult(Result.Fail<AuthorizedMountContext>("denied"));
        }
        var space = new AuthorizedSpaceContext(1, _space, _actor, 2, [], SpaceAuthorizationSource.Membership);
        return Task.FromResult(Result.Ok(new AuthorizedMountContext(space, SpaceStatus.Active, 5, _mount,
            [SpacePermission.FilesRead, SpacePermission.MountView])));
    }
}
