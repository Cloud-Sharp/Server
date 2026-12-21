using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Workers;
using CloudSharp.Core.Messaging;
using CloudSharp.Core.UseCases.Notifications.Projections;
using CloudSharp.Core.UseCases.Workers.DeadLetterConfirmations;
using CloudSharp.Core.UseCases.Workers.Executions;
using CloudSharp.Core.UseCases.Workers.LeaseRenewals;
using FluentResults;
using NUnit.Framework;

namespace CloudSharp.Core.Tests.UseCases.Workers;

[TestFixture]
public sealed class WorkerJobCommandTests
{
    private static readonly Guid Id = Guid.CreateVersion7();
    private static readonly StreamEvent Source = new(
        Id, "FileScanFailed", 1, DateTimeOffset.UnixEpoch, "File", Guid.CreateVersion7(), new EventHeaders(),
        new EventPayload(AggregateVersion: 1, SpacePublicId: Guid.CreateVersion7(), MountPublicId: Guid.CreateVersion7()));

    [Test]
    public void Validate_ShouldAcceptMissingEnvelopeAndUnreadableBodyForRouting()
    {
        var validator = new ExecuteWorkerJobCommandValidator();
        var command = new ExecuteWorkerJobCommand("notification", "consumer", "1-0", null, null, null);

        Assert.That(validator.Validate(command).IsValid, Is.True);
        Assert.That(validator.Validate(command with { EventId = Id, EventType = Source.EventType }).IsValid, Is.True);
        Assert.That(validator.Validate(command with { EventId = Id, EventType = "FutureEvent" }).IsValid, Is.True);
    }

    [Test]
    public void Validate_ShouldAcceptValidWorkerCommands()
    {
        var key = new JobExecutionKey(Id, "notification");

        Assert.That(new ExecuteWorkerJobCommandValidator().Validate(new ExecuteWorkerJobCommand(
            key.ConsumerGroup, "worker-1", "1-0", Id, Source.EventType, Source)).IsValid, Is.True);
        Assert.That(new ProjectNotificationsCommandValidator().Validate(new ProjectNotificationsCommand(Source)).IsValid,
            Is.True);
        Assert.That(new RenewJobLeaseCommandValidator().Validate(new RenewJobLeaseCommand(
            new JobLease(Id, 1, TimeSpan.FromMinutes(1)))).IsValid, Is.True);
        Assert.That(new ConfirmJobDeadLetterCommandValidator().Validate(new ConfirmJobDeadLetterCommand(
            key, Guid.CreateVersion7(), 1, Guid.CreateVersion7(), "2-0")).IsValid, Is.True);
    }

    [Test]
    public async Task ExecuteAsync_ShouldRejectInvalidDeliveryReferences()
    {
        var harness = new WorkerJobTestHarness();
        var command = new ExecuteWorkerJobCommand(" ", new string('x', 101), "", null, null, null);

        AssertFields(await harness.ExecuteWorkerJob.ExecuteAsync(command),
            "ConsumerGroup", "ConsumerName", "SourceMessageId");
        harness.AssertNoDependencyCalls();
    }

    [Test]
    public async Task ExecuteAsync_ShouldRejectInvalidNotificationSources()
    {
        var harness = new WorkerJobTestHarness();
        AssertFields(await harness.ProjectNotifications.ExecuteAsync(new ProjectNotificationsCommand(null!)), "Source");
        AssertFields(await harness.ProjectNotifications.ExecuteAsync(
            new ProjectNotificationsCommand(Source with { EventVersion = 2 })), "Source");
        AssertFields(await harness.ProjectNotifications.ExecuteAsync(
            new ProjectNotificationsCommand(Source with { EventType = "FileCreated" })), "Source");
        harness.AssertNoDependencyCalls();
    }

    [Test]
    public async Task ExecuteAsync_ShouldRejectInvalidLease()
    {
        var harness = new WorkerJobTestHarness();
        AssertFields(await harness.RenewJobLease.ExecuteAsync(new RenewJobLeaseCommand(default)),
            "Lease.JobId", "Lease.Attempt", "Lease.Duration");
        harness.AssertNoDependencyCalls();
    }

    [Test]
    public async Task ExecuteAsync_ShouldRejectInvalidDeadLetterReceipt()
    {
        var harness = new WorkerJobTestHarness();
        var command = new ConfirmJobDeadLetterCommand(default, Guid.Empty, 0, Guid.Empty, " ");

        AssertFields(await harness.ConfirmJobDeadLetter.ExecuteAsync(command),
            "Key.SourceEventId", "Key.ConsumerGroup", "JobId", "Attempt", "FailureId", "DlqMessageId");
        harness.AssertNoDependencyCalls();
    }

    [Test]
    public void ExecuteAsync_ShouldGuardNullAndCancellationBeforeValidation()
    {
        var harness = new WorkerJobTestHarness();
        Assert.That(async () => await harness.ExecuteWorkerJob.ExecuteAsync(null!), Throws.ArgumentNullException);
        Assert.That(async () => await harness.ProjectNotifications.ExecuteAsync(null!), Throws.ArgumentNullException);
        Assert.That(async () => await harness.RenewJobLease.ExecuteAsync(null!), Throws.ArgumentNullException);
        Assert.That(async () => await harness.ConfirmJobDeadLetter.ExecuteAsync(null!), Throws.ArgumentNullException);

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.That(async () => await harness.ExecuteWorkerJob.ExecuteAsync(
            new ExecuteWorkerJobCommand("", "", "", null, null, null), cancelled.Token),
            Throws.InstanceOf<OperationCanceledException>());
        Assert.That(async () => await harness.ProjectNotifications.ExecuteAsync(
            new ProjectNotificationsCommand(null!), cancelled.Token),
            Throws.InstanceOf<OperationCanceledException>());
        Assert.That(async () => await harness.RenewJobLease.ExecuteAsync(
            new RenewJobLeaseCommand(default), cancelled.Token),
            Throws.InstanceOf<OperationCanceledException>());
        Assert.That(async () => await harness.ConfirmJobDeadLetter.ExecuteAsync(
            new ConfirmJobDeadLetterCommand(default, Guid.Empty, 0, Guid.Empty, " "), cancelled.Token),
            Throws.InstanceOf<OperationCanceledException>());

        harness.AssertNoDependencyCalls();
    }

    private static void AssertFields<T>(Result<T> result, params string[] fields)
    {
        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors.Select(error => error.Metadata["PropertyName"]), Is.EquivalentTo(fields));
        Assert.That(result.Errors.Select(error => error.Metadata["ErrorCode"]), Is.All.EqualTo(ErrorCodes.Job.SchemaUnsupported));
    }
}
