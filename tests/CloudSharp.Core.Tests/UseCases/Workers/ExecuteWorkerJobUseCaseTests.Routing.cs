using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Abstractions.Persistence.Workers;
using CloudSharp.Core.Domain.Workers;
using CloudSharp.Core.Messaging;
using CloudSharp.Core.UseCases.Workers.Dtos;
using CloudSharp.Core.UseCases.Workers.Executions;
using NUnit.Framework;
using static CloudSharp.Core.Tests.UseCases.Workers.WorkerJobTestData;

namespace CloudSharp.Core.Tests.UseCases.Workers;

public sealed partial class ExecuteWorkerJobUseCaseTests
{
    private static IEnumerable<TestCaseData> InvalidDeliveryReferenceCases()
    {
        string[] fields = ["ConsumerGroup", "ConsumerName", "SourceMessageId"];
        string?[] values = [null, " ", new string('x', 101)];
        var valid = DefaultTrashCommand();
        var unidentified = new ExecuteWorkerJobCommand(
            TrashGroup, TrashConsumer, DefaultMessageId, null, null, null);
        foreach (var field in fields)
        {
            foreach (var value in values)
            {
                foreach (var (name, command) in new[]
                         {
                             ("validBody", WithField(valid, field, value)),
                             ("nullEnvelope", WithField(unidentified, field, value)),
                         })
                {
                    yield return new TestCaseData(command, field)
                        .SetName($"Invalid {field} {value ?? "null"}-{value?.Length} ({name})");
                }
            }
        }

        static ExecuteWorkerJobCommand WithField(ExecuteWorkerJobCommand command, string field, string? value) =>
            field switch
            {
                "ConsumerGroup" => command with { ConsumerGroup = value! },
                "ConsumerName" => command with { ConsumerName = value! },
                "SourceMessageId" => command with { SourceMessageId = value! },
                _ => throw new ArgumentOutOfRangeException(nameof(field)),
            };
    }

    [TestCaseSource(nameof(InvalidDeliveryReferenceCases))]
    [Property("CaseId", "WK-01-01")]
    public async Task ExecuteAsync_ShouldRejectInvalidDeliveryReferencesBeforeDependencies(
        ExecuteWorkerJobCommand command, string field)
    {
        var harness = new WorkerJobTestHarness();

        var result = await harness.ExecuteWorkerJob.ExecuteAsync(command);

        WorkerJobAssertions.AssertValidationFailure(result, field);
        harness.AssertNoDependencyCalls();
    }

    private static IEnumerable<TestCaseData> UnidentifiableCases()
    {
        var bodyEventId = PublicId(77);
        var bodies = new StreamEvent?[] { null, TrashRequested(bodyEventId) };
        (Guid? EventId, string? EventType)[] identities =
        [
            (null, TrashEventType),
            (Guid.Empty, TrashEventType),
            (V4Id, TrashEventType),
            (EventId, null),
            (EventId, " "),
        ];
        foreach (var group in new[] { NotificationGroup, TrashGroup })
        {
            foreach (var (eventId, eventType) in identities)
            {
                foreach (var body in bodies)
                {
                    var command = new ExecuteWorkerJobCommand(
                        group, $"{group}-w1", DefaultMessageId, eventId, eventType, body);
                    yield return new TestCaseData(group, command)
                        .SetName($"{group} event={eventId?.ToString() ?? "null"} type={eventType ?? "null"} " +
                                 $"body={(body is null ? "null" : "valid")}");
                }
            }
        }
    }

    [TestCaseSource(nameof(UnidentifiableCases))]
    [Property("CaseId", "WK-01-02")]
    public async Task ExecuteAsync_ShouldHoldUnidentifiableWithoutReadingBody(
        string group, ExecuteWorkerJobCommand command)
    {
        var harness = new WorkerJobTestHarness();

        var result = await harness.ExecuteWorkerJob.ExecuteAsync(command);

        Assert.That(group, Is.AnyOf(NotificationGroup, TrashGroup));
        WorkerJobAssertions.AssertHold(result, JobHoldReason.Unidentifiable);
        harness.AssertNoDependencyCalls();
    }

    private static IEnumerable<TestCaseData> UncatalogedCases()
    {
        foreach (var group in AllGroups)
        {
            foreach (var eventType in new[] { "FutureEvent", "trashOperationRequested" })
            {
                yield return new TestCaseData(group, eventType)
                    .SetName($"{group} {eventType}");
            }
        }
    }

    [TestCaseSource(nameof(UncatalogedCases))]
    [Property("CaseId", "WK-01-03")]
    public async Task ExecuteAsync_ShouldHoldUncatalogedEvent(string group, string eventType)
    {
        var harness = new WorkerJobTestHarness();
        var command = new ExecuteWorkerJobCommand(
            group, $"{group}-w1", DefaultMessageId, EventId, eventType, null);

        var result = await harness.ExecuteWorkerJob.ExecuteAsync(command);

        WorkerJobAssertions.AssertHold(result, JobHoldReason.Uncataloged);
        harness.AssertNoDependencyCalls();
    }

    private static IEnumerable<TestCaseData> OutOfScopeCases()
    {
        var folderBody = FolderRenamed(EventId);
        foreach (var group in AllGroups)
        {
            foreach (var body in new[] { folderBody, null })
            {
                yield return new TestCaseData(group, "FolderRenamed", body)
                    .SetName($"{group} FolderRenamed {(body is null ? "null" : "valid")}");
            }
        }

        var failedBody = FileScanFailed(EventId);
        foreach (var group in new[] { TrashGroup, FileAnalysisGroup, MalwareScanGroup, MetadataGroup })
        {
            foreach (var body in new[] { failedBody, null })
            {
                yield return new TestCaseData(group, NotificationEventType, body)
                    .SetName($"{group} {NotificationEventType} {(body is null ? "null" : "valid")}");
            }
        }

        var trashBody = TrashRequested(EventId);
        foreach (var group in new[] { NotificationGroup, FileAnalysisGroup, MalwareScanGroup, MetadataGroup })
        {
            foreach (var body in new[] { trashBody, null })
            {
                yield return new TestCaseData(group, TrashEventType, body)
                    .SetName($"{group} {TrashEventType} {(body is null ? "null" : "valid")}");
            }
        }
    }

    [TestCaseSource(nameof(OutOfScopeCases))]
    [Property("CaseId", "WK-01-04")]
    public async Task ExecuteAsync_ShouldAckOutOfScopeWithoutDependencies(
        string group, string eventType, StreamEvent? message)
    {
        var harness = new WorkerJobTestHarness();
        var command = new ExecuteWorkerJobCommand(
            group, $"{group}-w1", DefaultMessageId, EventId, eventType, message);

        var result = await harness.ExecuteWorkerJob.ExecuteAsync(command);

        WorkerJobAssertions.AssertAck(result, JobAckReason.OutOfScope);
        harness.AssertNoDependencyCalls();
    }

    private static IEnumerable<(string AnalysisType, string Responsible)> AnalysisAssignments()
    {
        yield return ("MALWARE_SCAN", MalwareScanGroup);
        yield return ("METADATA", MetadataGroup);
        yield return ("THUMBNAIL", MetadataGroup);
    }

    private static IEnumerable<TestCaseData> OutOfScopeAnalysisRoutingCases()
    {
        foreach (var (analysisType, responsible) in AnalysisAssignments())
        {
            foreach (var group in new[] { FileAnalysisGroup, MalwareScanGroup, MetadataGroup }
                         .Where(group => group != responsible))
            {
                yield return new TestCaseData(analysisType, group)
                    .SetName($"{analysisType} in {group}");
            }
        }
    }

    private static IEnumerable<TestCaseData> AssignedAnalysisRoutingCases()
    {
        foreach (var (analysisType, responsible) in AnalysisAssignments())
        {
            yield return new TestCaseData(analysisType, responsible)
                .SetName($"{analysisType} in {responsible}");
        }
    }

    [TestCaseSource(nameof(OutOfScopeAnalysisRoutingCases))]
    [Property("CaseId", "WK-01-05")]
    public async Task ExecuteAsync_ShouldAckOutOfScopeForAnalysisAssignedToAnotherGroup(
        string analysisType, string group)
    {
        var harness = new WorkerJobTestHarness();
        var command = new ExecuteWorkerJobCommand(
            group, $"{group}-w1", DefaultMessageId, EventId, AnalysisEventType,
            FileAnalysisPlanned(EventId, analysisType));

        var result = await harness.ExecuteWorkerJob.ExecuteAsync(command);

        WorkerJobAssertions.AssertAck(result, JobAckReason.OutOfScope);
        harness.AssertNoDependencyCalls();
    }

    [TestCaseSource(nameof(AssignedAnalysisRoutingCases))]
    [Property("CaseId", "WK-01-05")]
    public async Task ExecuteAsync_ShouldReadHistoryInAssignedGroupForAnalysisType(
        string analysisType, string group)
    {
        var harness = new WorkerJobTestHarness();
        var delivery = Delivery(group, DefaultMessageId, $"{group}-w1", AnalysisEventType, 2);
        harness.Repository.EnqueueRead(Succeeded(delivery));
        var command = new ExecuteWorkerJobCommand(
            group, $"{group}-w1", DefaultMessageId, EventId, AnalysisEventType,
            FileAnalysisPlanned(EventId, analysisType));

        var result = await harness.ExecuteWorkerJob.ExecuteAsync(command);

        WorkerJobAssertions.AssertAck(result, JobAckReason.AlreadyCompleted);
        Assert.That(harness.Repository.ReadCalls, Has.Count.EqualTo(1));
        Assert.That(harness.Repository.ReadCalls[0].Key, Is.EqualTo(new JobExecutionKey(EventId, group)));
        Assert.Multiple(() =>
        {
            Assert.That(harness.Repository.AcquireCalls, Is.Empty);
            Assert.That(harness.Repository.FinishCalls, Is.Empty);
            Assert.That(harness.Repository.StageCalls, Is.Empty);
            Assert.That(harness.Heartbeat.Starts, Is.Empty);
        });
    }

    private static IEnumerable<(string Name, StreamEvent? Message)> MalformedAnalysisVariants()
    {
        yield return ("null message", null);
        yield return ("unsupported version", FileAnalysisPlanned(EventId, "MALWARE_SCAN", eventVersion: 2));
        yield return ("missing analysis type", FileAnalysisPlanned(EventId, null));
        yield return ("unknown analysis type", FileAnalysisPlanned(EventId, "OCR"));
        yield return ("case-mismatched analysis type", FileAnalysisPlanned(EventId, "malware_scan"));
    }

    private static IEnumerable<TestCaseData> MalformedAnalysisOtherGroupCases()
    {
        foreach (var (name, message) in MalformedAnalysisVariants())
        {
            foreach (var group in new[] { MalwareScanGroup, MetadataGroup })
            {
                yield return new TestCaseData(message, group).SetName($"{name} in {group}");
            }
        }
    }

    private static IEnumerable<TestCaseData> MalformedAnalysisFileAnalysisCases() =>
        MalformedAnalysisVariants().Select(variant =>
            new TestCaseData(variant.Message).SetName(variant.Name));

    [TestCaseSource(nameof(MalformedAnalysisOtherGroupCases))]
    [Property("CaseId", "WK-01-06")]
    public async Task ExecuteAsync_ShouldAckOutOfScopeForMalformedAnalysisInOtherGroups(
        StreamEvent? message, string group)
    {
        var harness = new WorkerJobTestHarness();
        var command = new ExecuteWorkerJobCommand(
            group, $"{group}-w1", DefaultMessageId, EventId, AnalysisEventType, message);

        var result = await harness.ExecuteWorkerJob.ExecuteAsync(command);

        WorkerJobAssertions.AssertAck(result, JobAckReason.OutOfScope);
        harness.AssertNoDependencyCalls();
    }

    [TestCaseSource(nameof(MalformedAnalysisFileAnalysisCases))]
    [Property("CaseId", "WK-01-06")]
    public async Task ExecuteAsync_ShouldQuarantineMalformedAnalysisInFileAnalysisGroup(StreamEvent? message)
    {
        var harness = new WorkerJobTestHarness();
        var slot = new AcquiredSlot();
        EnqueueLeasedStart(harness, slot);
        harness.Repository.EnqueueRead(() => slot.Require());
        harness.Repository.EnqueueFinish(completion =>
            FailedFrom(completion, slot.Require().Delivery, Now, slot.Require().JobId));
        var command = new ExecuteWorkerJobCommand(
            FileAnalysisGroup, $"{FileAnalysisGroup}-w1", DefaultMessageId, EventId, AnalysisEventType, message);

        var result = await harness.ExecuteWorkerJob.ExecuteAsync(command);

        var start = harness.Repository.AcquireCalls.Single().Claim as JobClaim.Start;
        Assert.That(start, Is.Not.Null);
        var startClaim = start!;
        Assert.Multiple(() =>
        {
            Assert.That(startClaim.Delivery.Key, Is.EqualTo(new JobExecutionKey(EventId, FileAnalysisGroup)));
            Assert.That(startClaim.Delivery.JobType, Is.EqualTo(AnalysisEventType));
            Assert.That(startClaim.Delivery.JobVersion, Is.EqualTo(1));
            Assert.That(startClaim.Duration, Is.EqualTo(Lease));
            WorkerJobAssertions.AssertPublicId(startClaim.JobId);
        });
        Assert.That(harness.Handlers.Lookups, Is.Empty);
        var finish = harness.Repository.FinishCalls.Single();
        var failed = finish.Completion as JobCompletion.Failed;
        Assert.That(failed, Is.Not.Null);
        var failedCompletion = failed!;
        Assert.Multiple(() =>
        {
            Assert.That(failedCompletion.ErrorCode, Is.EqualTo(ErrorCodes.Job.SchemaUnsupported));
            Assert.That(failedCompletion.Lease, Is.EqualTo(slot.Require().Lease));
            WorkerJobAssertions.AssertPublicId(failedCompletion.FailureId);
        });
        var failure = WorkerJobAssertions.AssertDeadLetter(result);
        Assert.Multiple(() =>
        {
            Assert.That(failure.Key, Is.EqualTo(new JobExecutionKey(EventId, FileAnalysisGroup)));
            Assert.That(failure.JobId, Is.EqualTo(slot.Require().JobId));
            Assert.That(failure.Attempt, Is.EqualTo(1));
            Assert.That(failure.FailureId, Is.EqualTo(failedCompletion.FailureId));
            Assert.That(failure.FailedAt, Is.EqualTo(Now));
            Assert.That(failure.ErrorCode, Is.EqualTo(ErrorCodes.Job.SchemaUnsupported));
            Assert.That(failure.SourceMessageId, Is.EqualTo(DefaultMessageId));
        });
        var entries = harness.Log.Entries;
        WorkerJobAssertions.AssertOrdered(entries,
            "tx1:repo.read", "tx1:repo.acquire.start", "transaction.commit:1", "tx2:repo.finish",
            "transaction.commit:2");
    }
}
