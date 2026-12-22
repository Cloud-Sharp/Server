using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Common.Event;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.Domain.FileAnalyses.Event;
using CloudSharp.Core.Domain.ShareLinks.Event;
using CloudSharp.Core.Domain.TrashOperations.Event;
using CloudSharp.Core.Messaging;
using CloudSharp.Core.UseCases.Notifications;
using NUnit.Framework;

namespace CloudSharp.Core.Tests.Messaging;

[TestFixture]
public sealed class EventCatalogTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 16, 0, 0, 0, TimeSpan.Zero);

    private sealed record Unmapped(DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);

    [Test]
    public void DomainEvents_ShouldHaveExactlyOnePublicMappingOrExplicitExclusion()
    {
        var events = typeof(IDomainEvent).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(IDomainEvent).IsAssignableFrom(t));
        var registered = new HashSet<string>();
        foreach (var type in events)
        {
            var excluded = EventCatalog.IsInternal(type);
            Assert.That(EventCatalog.IsRegistered(type), Is.Not.EqualTo(excluded), type.Name);
            var instance = Create(type);
            var mapped = EventCatalog.Map(instance, "trace");
            if (excluded)
            {
                Assert.That(mapped, Is.Null, type.Name);
                continue;
            }

            Assert.That(mapped, Is.Not.Null, type.Name);
            var message = mapped.Message;
            Assert.That(registered.Add(message.EventType), Is.True, type.Name);
            Assert.That(message.EventId, Is.EqualTo(instance.EventId));
            Assert.That(message.Headers.CorrelationId, Is.EqualTo("trace"));
            var route = EventCatalog.Routes[message.EventType];
            Assert.That(route.Screen != ScreenUpdate.None || route.Group is not null, Is.True, type.Name);
            Assert.That(EventCatalog.IsValid(message, route), Is.True, type.Name);
            var plan = NotificationProjection.Plan(message);
            Assert.That(plan is not null, Is.EqualTo(route.Group == Consumers.Notification), type.Name);
        }
        Assert.That(registered, Is.EquivalentTo(EventCatalog.Routes.Keys));
        Assert.That(() => EventCatalog.Map(new Unmapped(Now)), Throws.InvalidOperationException);
    }

    [TestCase(ScreenUpdate.Contents, "FileCreated FileRenamed FileMoved FileTagsChanged FolderCreated FolderRenamed FolderMoved")]
    [TestCase(ScreenUpdate.Analysis, "FileAnalysisCompleted FileAnalysisPartiallyCompleted FileAnalysisFailed")]
    [TestCase(ScreenUpdate.Scan, "FileScanPassed FileScanFailed FileMalwareDetected FileMalwareReleased")]
    [TestCase(ScreenUpdate.Tree, "TreeTrashed TreeRestored TreePurged")]
    [TestCase(ScreenUpdate.Trash, "TrashOperationFailed")]
    [TestCase(ScreenUpdate.Mounts, "MountCreated MountUpdated MountArchived MountReactivated MountPermissionsChanged")]
    [TestCase(ScreenUpdate.Tags, "TagCreated TagUpdated TagDeleted TagsMerged")]
    [TestCase(ScreenUpdate.Shares, "ShareLinkCreated ShareLinkUpdated ShareLinkDisabled ShareLinkActivated ShareLinkExpired ShareLinkRevoked")]
    [TestCase(ScreenUpdate.Access, "SpaceArchived SpaceReactivated SpaceDeletionStarted SpaceOwnershipTransferred SpaceRolePermissionsChanged SpaceRoleDeleted")]
    [TestCase(ScreenUpdate.MemberAccess, "SpaceMemberJoined SpaceMemberActivated SpaceMemberLeft SpaceMemberRemoved SpaceMemberRolesReplaced SpaceMemberSuspended")]
    [TestCase(ScreenUpdate.None, "FileAnalysisPlanned MalwareScanDisabled TrashOperationRequested SpaceInviteAccepted")]
    public void ScreenUpdates_ShouldMatchContracts(ScreenUpdate screen, string names)
    {
        var actual = EventCatalog.Routes.Values.Where(r => r.Screen == screen).Select(r => r.Name);
        Assert.That(actual, Is.EquivalentTo(names.Split(' ')));
    }

    [TestCase(Consumers.FileAnalysis, "FileCreated FileAnalysisPlanned MalwareScanDisabled")]
    [TestCase(Consumers.Trash, "TrashOperationRequested")]
    [TestCase(Consumers.Notification, "FileMalwareDetected FileMalwareReleased FileScanFailed TreePurged TrashOperationFailed " +
        "SpaceDeletionStarted SpaceOwnershipTransferred SpaceMemberRolesReplaced SpaceMemberSuspended SpaceInviteAccepted")]
    public void WorkerGroups_ShouldMatchContracts(string group, string names)
    {
        var actual = EventCatalog.Routes.Values.Where(r => r.Group == group).Select(r => r.Name);
        Assert.That(actual, Is.EquivalentTo(names.Split(' ')));
    }

    [Test]
    public void TrashNotifications_ShouldRequireRequesterAndTerminalFailure()
    {
        var operation = Guid.CreateVersion7();
        var space = Guid.CreateVersion7();
        var mount = Guid.CreateVersion7();
        var requester = Guid.CreateVersion7();
        NotificationPlan? Plan(DomainEvent e) => NotificationProjection.Plan(EventCatalog.Map(e)!.Message);
        var transient = new TrashOperationFailed(operation, space, mount, requester, "TEMPORARY", Now);
        Assert.That(Plan(transient), Is.Null);
        var final = new TrashOperationFailed(operation, space, mount, requester, ErrorCodes.Trash.RetryExhausted, Now);
        Assert.That(Plan(final)!.Users, Is.EqualTo(new[] { requester }));
        Assert.That(Plan(final with { RequesterPublicId = null }), Is.Null);
        Assert.That(Plan(new TreePurged(operation, space, mount, null, Now)), Is.Null);
        Assert.That(Plan(new TreePurged(operation, space, mount, requester, Now))!.Type, Is.EqualTo("TREE_PURGED"));
    }

    [Test]
    public void Map_ShouldKeepScheduleSeparateAndRejectMissingScreenTarget()
    {
        var scheduled = new FileAnalysisPlanned(Guid.CreateVersion7(), FileAnalysisType.Metadata, Now.AddHours(1), Now);
        var mapped = EventCatalog.Map(scheduled)!;
        Assert.That(mapped.AvailableAt, Is.EqualTo(Now.AddHours(1)));
        Assert.That(mapped.Message.OccurredAt, Is.EqualTo(Now));
        var missing = new FileAnalysisCompleted(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.Empty,
            Guid.CreateVersion7(), FileAnalysisType.Metadata, Now);
        Assert.That(() => EventCatalog.Map(missing), Throws.InvalidOperationException);
    }

    private static IDomainEvent Create(Type type)
    {
        var ctor = type.GetConstructors().Single();
        var args = ctor.GetParameters().Select(p => Value(p.ParameterType)).ToArray();
        return (IDomainEvent)ctor.Invoke(args);

        static object Value(Type type)
        {
            if (type == typeof(Guid) || type == typeof(Guid?)) return Guid.CreateVersion7();
            if (type == typeof(DateTimeOffset)) return Now;
            if (type == typeof(long)) return 1L;
            if (type == typeof(FileAnalysisType)) return FileAnalysisType.Metadata;
            if (type == typeof(ShareLinkRevocationReason)) return ShareLinkRevocationReason.TargetPurged;
            if (type == typeof(string)) return ErrorCodes.Trash.RetryExhausted;
            throw new InvalidOperationException(type.Name);
        }
    }
}
