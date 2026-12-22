using CloudSharp.Core.Abstractions.Persistence.Workers;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Workers;
using CloudSharp.Core.Messaging;
using CloudSharp.Core.UseCases.Workers;
using NUnit.Framework;

namespace CloudSharp.Core.Tests.UseCases.Workers;

public sealed class JobDeliveryPolicyTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch.AddDays(20_000);
    private static readonly TimeSpan Grace = TimeSpan.FromMinutes(1);

    [TestCase("MALWARE_SCAN", Consumers.MalwareScan)]
    [TestCase("METADATA", Consumers.Metadata)]
    [TestCase("THUMBNAIL", Consumers.Metadata)]
    public void Evaluate_ShouldUseOnlyAssignedGroupAndHonorContractQuarantine(string type, string group)
    {
        var snapshot = new JobDeliverySnapshot(Guid.CreateVersion7(), "FileAnalysisPlanned", 1, type,
            JobPublicationStatus.Published, Now - Grace, Now,
            [new(Consumers.Notification, JobExecutionStatus.Dead, ErrorCodes.Job.ProcessingFailed),
             new(group, JobExecutionStatus.Succeeded, null)]);
        Assert.That(JobDeliveryPolicy.Evaluate(snapshot, Grace), Is.EqualTo(JobDeliveryState.Succeeded));
        var violation = new JobGroupExecution(Consumers.FileAnalysis, JobExecutionStatus.Failed, ErrorCodes.Job.SchemaUnsupported);
        Assert.That(JobDeliveryPolicy.Evaluate(snapshot with { Executions = [.. snapshot.Executions, violation] }, Grace),
            Is.EqualTo(JobDeliveryState.Quarantined));
    }

    [Test]
    public void Evaluate_ShouldWaitThroughGraceAndResolveLateCompletion()
    {
        var snapshot = new JobDeliverySnapshot(Guid.CreateVersion7(), "TrashOperationRequested", 1, null,
            JobPublicationStatus.Published, Now - Grace, Now,
            [new(Consumers.Metadata, JobExecutionStatus.Succeeded, null)]);
        Assert.That(JobDeliveryPolicy.Evaluate(null, Grace), Is.EqualTo(JobDeliveryState.None));
        Assert.That(JobDeliveryPolicy.Evaluate(snapshot, Grace), Is.EqualTo(JobDeliveryState.InFlight));
        snapshot = snapshot with { ObservedAt = Now.AddTicks(1) };
        Assert.That(JobDeliveryPolicy.Evaluate(snapshot, Grace), Is.EqualTo(JobDeliveryState.Suspected));
        snapshot = snapshot with { Executions = [new(Consumers.Trash, JobExecutionStatus.Succeeded, null)] };
        Assert.That(JobDeliveryPolicy.Evaluate(snapshot, Grace), Is.EqualTo(JobDeliveryState.Succeeded));
    }
}
