using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Messaging;
using CloudSharp.Core.UseCases.Notifications;
using CloudSharp.Core.UseCases.Notifications.Dtos;
using CloudSharp.Core.UseCases.Notifications.Projections;
using NUnit.Framework;
using static CloudSharp.Core.Tests.UseCases.Workers.WorkerJobTestData;

namespace CloudSharp.Core.Tests.UseCases.Workers;

[TestFixture]
public sealed class ProjectNotificationsUseCaseTests
{
    private static readonly Guid Uploader = PublicId(701);
    private static readonly Guid Requester = PublicId(702);
    private static readonly Guid PreviousOwner = PublicId(703);
    private static readonly Guid NewOwner = PublicId(704);
    private static readonly Guid TargetUser = PublicId(705);
    private static readonly Guid Inviter = PublicId(706);

    private static IEnumerable<TestCaseData> InvalidSourceCases()
    {
        var detectedWithoutUploader = FileMalwareDetected(EventId) with
        {
            Payload = FileMalwareDetected(EventId).Payload with { UploaderPublicId = null },
        };
        yield return new TestCaseData(new ProjectNotificationsCommand(null!)).SetName("null source");
        yield return new TestCaseData(new ProjectNotificationsCommand(FileCreated(EventId)))
            .SetName("non-notification event");
        yield return new TestCaseData(new ProjectNotificationsCommand(
                FileScanFailed(EventId) with { EventType = "FutureEvent" }))
            .SetName("uncataloged event");
        yield return new TestCaseData(new ProjectNotificationsCommand(FileScanFailed(EventId, eventVersion: 2)))
            .SetName("unsupported version");
        yield return new TestCaseData(new ProjectNotificationsCommand(detectedWithoutUploader))
            .SetName("missing uploader");
        yield return new TestCaseData(new ProjectNotificationsCommand(TreePurged(EventId, Guid.Empty)))
            .SetName("empty requester");
    }

    [TestCaseSource(nameof(InvalidSourceCases))]
    [Property("CaseId", "WK-02-01")]
    public async Task ExecuteAsync_ShouldRejectInvalidSourceWithoutStaging(ProjectNotificationsCommand command)
    {
        var harness = new WorkerJobTestHarness();

        var result = await harness.ProjectNotifications.ExecuteAsync(command);

        WorkerJobAssertions.AssertValidationFailure(result, "Source");
        harness.AssertNoDependencyCalls();
        Assert.That(harness.NotificationStore.StageCalls, Is.Empty);
    }

    private static IEnumerable<TestCaseData> NoRecipientCases()
    {
        yield return new TestCaseData(new ProjectNotificationsCommand(
                TreePurged(EventId, requesterPublicId: null)))
            .SetName("TreePurged without requester");
        yield return new TestCaseData(new ProjectNotificationsCommand(
                TrashOperationFailed(ErrorCodes.Common.ResourceNotFound, EventId, Requester)))
            .SetName("TrashOperationFailed resource not found");
        yield return new TestCaseData(new ProjectNotificationsCommand(
                TrashOperationFailed(ErrorCodes.Trash.RetryExhausted, EventId, requesterPublicId: null)))
            .SetName("TrashOperationFailed without requester");
    }

    [TestCaseSource(nameof(NoRecipientCases))]
    [Property("CaseId", "WK-02-02")]
    public async Task ExecuteAsync_ShouldSucceedWithoutStagingWhenNoRecipients(ProjectNotificationsCommand command)
    {
        var harness = new WorkerJobTestHarness();

        var result = await harness.ProjectNotifications.ExecuteAsync(command);

        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value, Is.Not.Null);
        harness.AssertNoDependencyCalls();
        Assert.Multiple(() =>
        {
            Assert.That(harness.NotificationStore.StageCalls, Is.Empty);
            Assert.That(harness.NotificationStore.ContainsCalls, Is.Empty);
            Assert.That(harness.NotificationStore.ReadAfterCalls, Is.Empty);
        });
    }

    private static IEnumerable<TestCaseData> ExpectedNotificationPlanCases()
    {
        yield return PlanCase("FileScanFailed", FileScanFailed(EventId),
            "FILE_SCAN_FAILED", Audience.SystemAdmins);
        yield return PlanCase("FileMalwareDetected",
            FileMalwareDetected(EventId, Uploader),
            "FILE_MALWARE_DETECTED", Audience.SpaceAndSystemAdmins, Uploader);
        yield return PlanCase("FileMalwareReleased",
            FileMalwareReleased(EventId, Uploader),
            "FILE_MALWARE_RELEASED", Audience.Individuals, Uploader);
        yield return PlanCase("TreePurged",
            TreePurged(EventId, Requester),
            "TREE_PURGED", Audience.Individuals, Requester);
        yield return PlanCase("TrashOperationFailed",
            TrashOperationFailed(ErrorCodes.Trash.RetryExhausted, EventId, Requester),
            "TRASH_OPERATION_FAILED", Audience.Individuals, Requester);
        yield return PlanCase("SpaceDeletionStarted",
            SpaceDeletionStarted(EventId),
            "SPACE_DELETION_STARTED", Audience.SpaceMembers);
        yield return PlanCase("SpaceOwnershipTransferred",
            SpaceOwnershipTransferred(PreviousOwner, NewOwner, EventId),
            "SPACE_OWNERSHIP_TRANSFERRED", Audience.Individuals, PreviousOwner, NewOwner);
        yield return PlanCase("SpaceMemberRolesReplaced",
            SpaceMemberRolesReplaced(TargetUser, EventId),
            "SPACE_MEMBER_ROLES_REPLACED", Audience.Individuals, TargetUser);
        yield return PlanCase("SpaceMemberSuspended",
            SpaceMemberSuspended(TargetUser, EventId),
            "SPACE_MEMBER_SUSPENDED", Audience.Individuals, TargetUser);
        yield return PlanCase("SpaceInviteAccepted",
            SpaceInviteAccepted(Inviter, EventId),
            "SPACE_INVITE_ACCEPTED", Audience.Individuals, Inviter);

        static TestCaseData PlanCase(
            string name, StreamEvent source, string expectedType, Audience audience, params Guid[] users) =>
            new TestCaseData(source, expectedType, audience, users).SetName(name);
    }

    [TestCaseSource(nameof(ExpectedNotificationPlanCases))]
    [Property("CaseId", "WK-02-03")]
    public async Task ExecuteAsync_ShouldStageExpectedPlanWithClockAndToken(
        StreamEvent source, string expectedType, Audience expectedAudience, Guid[] expectedUsers)
    {
        var harness = new WorkerJobTestHarness();
        using var cancellation = new CancellationTokenSource();
        var command = new ProjectNotificationsCommand(source);

        var result = await harness.ProjectNotifications.ExecuteAsync(command, cancellation.Token);

        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value, Is.Not.Null);
        Assert.That(result.Value, Is.EqualTo(new ProjectNotificationsResultDto()));
        var stage = harness.NotificationStore.StageCalls.Single();
        Assert.Multiple(() =>
        {
            Assert.That(stage.Source, Is.EqualTo(source));
            Assert.That(stage.Plan.Type, Is.EqualTo(expectedType));
            Assert.That(stage.Plan.Audience, Is.EqualTo(expectedAudience));
            Assert.That(stage.Plan.Users, Is.EqualTo(expectedUsers));
            Assert.That(stage.Now, Is.EqualTo(Now));
            Assert.That(stage.Token, Is.EqualTo(cancellation.Token));
            Assert.That(harness.NotificationStore.StageCalls, Has.Count.EqualTo(1));
            Assert.That(harness.NotificationStore.ContainsCalls, Is.Empty);
            Assert.That(harness.NotificationStore.ReadAfterCalls, Is.Empty);
            Assert.That(harness.Transactions.TransactionCount, Is.Zero);
            Assert.That(harness.Repository.ReadCalls, Is.Empty);
            Assert.That(harness.Repository.LockReadCalls, Is.Empty);
            Assert.That(harness.Repository.StageCalls, Is.Empty);
            Assert.That(harness.Repository.AcquireCalls, Is.Empty);
            Assert.That(harness.Repository.FinishCalls, Is.Empty);
            Assert.That(harness.UnitOfWork.SaveChangesCallCount, Is.Zero);
        });
    }

    private static IEnumerable<TestCaseData> StageFailureCases()
    {
        yield return new TestCaseData("dependency-unavailable").SetName("DEPENDENCY_UNAVAILABLE");
        yield return new TestCaseData("resource-not-found").SetName("RESOURCE_NOT_FOUND");
    }

    [TestCaseSource(nameof(StageFailureCases))]
    [Property("CaseId", "WK-02-04")]
    public async Task ExecuteAsync_ShouldPropagateStageAsyncFailure(string label)
    {
        var harness = new WorkerJobTestHarness();
        var error = label == "dependency-unavailable"
            ? CommonError.DependencyUnavailable()
            : CommonError.ResourceNotFound();
        harness.NotificationStore.StageFailures.Enqueue(error);
        var source = FileMalwareDetected(EventId, Uploader);

        var result = await harness.ProjectNotifications.ExecuteAsync(new ProjectNotificationsCommand(source));

        WorkerJobAssertions.AssertFailure(result, error);
        Assert.That(harness.NotificationStore.StageCalls, Has.Count.EqualTo(1));
        Assert.That(harness.NotificationStore.StageCalls[0].Source, Is.EqualTo(source));
    }
}
