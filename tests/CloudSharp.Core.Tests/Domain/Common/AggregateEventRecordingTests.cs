using CloudSharp.Core.Common.Tokens;
using CloudSharp.Core.Domain.Common.Event;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.Domain.Folders;
using CloudSharp.Core.Domain.Memberships;
using CloudSharp.Core.Domain.Memberships.Event;
using CloudSharp.Core.Domain.ShareLinks;
using CloudSharp.Core.Domain.ShareLinks.Event;
using CloudSharp.Core.Domain.TrashOperations;
using CloudSharp.Core.Messaging;
using NUnit.Framework;
using File = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Core.Tests.Domain.Common;

public sealed class AggregateEventRecordingTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly ContentLocation Location = new(Guid.CreateVersion7(), Guid.CreateVersion7());

    [Test]
    public void Membership_ShouldRecordTheSuccessfulSuspensionOnly()
    {
        var user = Guid.CreateVersion7();
        var member = SpaceMembership.Reconstitute(4, Guid.CreateVersion7(), 1, 2, SpaceMembershipStatus.Active,
            7, Now, Now, null, null, [MembershipRoleAssignment.Create(3, 5, Now)]);
        Assert.That(member.DomainEvents, Is.Empty);
        Assert.That(member.Suspend(Now.AddSeconds(-1), Location.SpacePublicId, user).IsFailed);
        Assert.That(member.DomainEvents, Is.Empty);
        Assert.That(member.Suspend(Now, Location.SpacePublicId, user).IsSuccess);
        Assert.That(member.Suspend(Now, Location.SpacePublicId, user).IsFailed);
        var change = (SpaceMemberSuspended)member.DomainEvents.Single();
        Assert.That(change.Version, Is.EqualTo(8));
        Assert.That(change.SpaceMembershipPublicId, Is.EqualTo(member.PublicId));
        Assert.That(change.UserPublicId, Is.EqualTo(user));
        Assert.That(change.SpacePublicId, Is.EqualTo(Location.SpacePublicId));
        Assert.That(change.OccurredAt, Is.EqualTo(Now));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void Content_ShouldRecordNameBeforeMoveAtTheSameVersion(bool file)
    {
        AggregateRoot item = file
            ? File.Create(1, 2, 3, 4, "old", "local", "a", 0, false, Now, location: Location).Value
            : Folder.Create(1, 2, 3, 4, "old", Now, Location).Value;
        var kind = file ? "File" : "Folder";
        foreach (var name in new[] { "new", "new" })
        {
            var result = item is File content
                ? content.UpdateNameAndParent(name, 5, Now, Location)
                : ((Folder)item).UpdateNameAndParent(name, 5, Now, Location);
            Assert.That(result.IsSuccess, Is.True);
        }
        var messages = Messages(item);
        Assert.That(messages.Select(e => e.EventType), Is.EqualTo(new[] { kind + "Created", kind + "Renamed", kind + "Moved" }));
        Assert.That(messages.Select(e => e.Payload.AggregateVersion), Is.EqualTo(new long[] { 1, 2, 2 }));
        Assert.That(messages.Select(e => e.EventId), Is.Unique);
        Assert.That(messages.All(e => e.Payload.MountPublicId == Location.MountPublicId));
    }

    [Test]
    public void ShareLink_ShouldRecordOnlyEffectiveChangesAndTheRevocationReason()
    {
        var link = ShareLink.Create(1, 2, 5, TokenHash.Reconstitute("hash"), ShareLinkTarget.Folder(1, 2, 3),
            new(), null, Now, Location).Value;
        Assert.That(link.Disable(Now).IsSuccess);
        Assert.That(link.Disable(Now).IsSuccess);
        Assert.That(link.Activate(Now).IsSuccess);
        Assert.That(link.Revoke(Now, ShareLinkRevocationReason.TargetPurged).IsSuccess);
        Assert.That(link.Activate(Now).IsFailed);
        var messages = Messages(link);
        Assert.That(messages.Select(e => e.EventType), Is.EqualTo(new[]
            { "ShareLinkCreated", "ShareLinkDisabled", "ShareLinkActivated", "ShareLinkRevoked" }));
        Assert.That(messages.Last().Payload.Reason, Is.EqualTo("TARGET_PURGED"));
    }

    [TestCase(TrashOperationType.Trash, "TreeTrashed")]
    [TestCase(TrashOperationType.Restore, "TreeRestored")]
    [TestCase(TrashOperationType.Purge, "TreePurged")]
    public void Trash_ShouldRecordRetryAndCompletionWithOriginalTarget(TrashOperationType type, string expected)
    {
        var user = Guid.CreateVersion7();
        var operation = TrashOperation.Create(1, 2, 4, type,
            new TrashOperationTarget(3, TrashOperationTargetType.Folder, Guid.CreateVersion7()), Now, Location, user).Value;
        Assert.That(operation.Start("a", Now.AddMinutes(1), Now).IsSuccess);
        Assert.That(operation.Fail("b", "TRANSIENT", Now).IsFailed);
        Assert.That(operation.Fail("a", "TRANSIENT", Now).IsSuccess);
        Assert.That(operation.Retry(Now).IsSuccess);
        Assert.That(operation.Start("b", Now.AddMinutes(1), Now).IsSuccess);
        Assert.That(operation.Complete("b", 2, Now).IsSuccess);
        var messages = Messages(operation);
        Assert.That(messages.Select(e => e.EventType), Is.EqualTo(new[]
            { "TrashOperationRequested", "TrashOperationFailed", "TrashOperationRequested", expected }));
        Assert.That(messages[1].Payload.RequesterPublicId, Is.EqualTo(user));
        Assert.That(messages.Last().Payload.MountPublicId, Is.EqualTo(Location.MountPublicId));
        if (type == TrashOperationType.Purge) Assert.That(messages.Last().Payload.RequesterPublicId, Is.EqualTo(user));
    }

    [Test]
    public void FileAnalysis_ShouldKeepRetryAvailabilitySeparateFromOccurrence()
    {
        var file = Guid.CreateVersion7();
        var analysis = FileAnalysis.Create(1, 2, 3, FileAnalysisType.Metadata, 1, Now,
            location: Location, filePublicId: file).Value;
        Assert.That(analysis.Start(Guid.CreateVersion7(), Now).IsSuccess);
        Assert.That(analysis.Fail("TIMEOUT", Now).IsSuccess);
        Assert.That(analysis.ScheduleRetry(Now, Now.AddMinutes(-1)).IsFailed);
        var retry = analysis.ScheduleRetry(Now, Now.AddMinutes(5)).Value;
        var planned = EventCatalog.Map(retry.DomainEvents.Single())!;
        Assert.That(planned.Message.OccurredAt, Is.EqualTo(Now));
        Assert.That(planned.AvailableAt, Is.EqualTo(Now.AddMinutes(5)));
        Assert.That(planned.Message.AggregatePublicId, Is.EqualTo(retry.PublicId));
        Assert.That(Messages(analysis).Last().Payload.FilePublicId, Is.EqualTo(file));
    }

    private static StreamEvent[] Messages(AggregateRoot owner) =>
        owner.DomainEvents.Select(e => EventCatalog.Map(e)!.Message).ToArray();
}
