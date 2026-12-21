using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Workers;
using NUnit.Framework;

namespace CloudSharp.Core.Tests.Domain.Workers;

[TestFixture]
public sealed class WorkerJobExecutionTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Duration = TimeSpan.FromSeconds(60);
    private static readonly JobDelivery Delivery = new(
        new JobExecutionKey(Guid.CreateVersion7(Now), "trash"), "1-0", "worker-1", "TrashOperationRequested", 1);

    private static WorkerJobExecution Start() => WorkerJobExecution.Create(Delivery, Now, Duration).Value;

    [Test]
    public void Create_ShouldStartFirstAttemptWithIndependentIdentity()
    {
        var job = Start();

        Assert.Multiple(() =>
        {
            Assert.That(job.JobId.Version, Is.EqualTo(7));
            Assert.That(job.JobId, Is.Not.EqualTo(Delivery.Key.SourceEventId));
            Assert.That(job.Delivery, Is.EqualTo(Delivery));
            Assert.That(job.Status, Is.EqualTo(JobExecutionStatus.Processing));
            Assert.That(job.Attempt, Is.EqualTo(1));
            Assert.That(job.StartedAt, Is.EqualTo(Now));
            Assert.That(job.HeartbeatAt, Is.EqualTo(Now));
            Assert.That(job.LeaseExpiresAt, Is.EqualTo(Now + Duration));
            Assert.That(job.Lease, Is.EqualTo(new JobLease(job.JobId, 1, Duration)));
            Assert.That(job.CompletedAt, Is.Null);
            Assert.That(job.FailureId, Is.Null);
        });
    }

    private static IEnumerable<JobDelivery> InvalidDeliveries()
    {
        yield return Delivery with { Key = default };
        yield return Delivery with { Key = Delivery.Key with { ConsumerGroup = " " } };
        yield return Delivery with { ConsumerName = new string('x', 101) };
        yield return Delivery with { SourceMessageId = "" };
        yield return Delivery with { JobType = new string('x', 151) };
        yield return Delivery with { JobVersion = 0 };
    }

    [TestCaseSource(nameof(InvalidDeliveries))]
    public void Create_ShouldRejectInvalidDelivery(JobDelivery delivery)
    {
        var result = WorkerJobExecution.Create(delivery, Now, Duration);

        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors[0].Metadata["ErrorCode"], Is.EqualTo(ErrorCodes.Job.SchemaUnsupported));
    }

    [Test]
    public void Create_ShouldRejectUnrepresentableLease()
    {
        Assert.That(WorkerJobExecution.Create(Delivery, Now, TimeSpan.Zero).IsFailed, Is.True);
        Assert.That(WorkerJobExecution.Create(Delivery, Now.ToOffset(TimeSpan.FromHours(9)), Duration).IsFailed, Is.True);
        Assert.That(WorkerJobExecution.Create(Delivery, DateTimeOffset.MaxValue, Duration).IsFailed, Is.True);
    }

    [Test]
    public void Renew_ShouldExtendTheCurrentAttemptOnly()
    {
        var job = Start();
        var lease = new JobLease(job.JobId, 1, Duration);
        var heartbeat = Now.AddSeconds(20);

        Assert.That(job.Renew(lease with { Duration = Duration * 2 }, heartbeat).IsFailed, Is.True);
        Assert.That(job.Renew(lease, heartbeat).IsSuccess, Is.True);
        Assert.That(job.HeartbeatAt, Is.EqualTo(heartbeat));
        Assert.That(job.LeaseExpiresAt, Is.EqualTo(heartbeat + Duration));
        Assert.That(job.TakeOver("worker-2", "2-0", Now + Duration, Duration).IsFailed, Is.True);
        Assert.That(job.Attempt, Is.EqualTo(1));
        Assert.That(job.Delivery, Is.EqualTo(Delivery));
        Assert.That(job.Succeed(lease, Now + Duration).IsSuccess, Is.True);
    }

    [Test]
    public void TakeOver_ShouldFenceExpiredAndSupersededAttempts()
    {
        var job = Start();
        var previous = new JobLease(job.JobId, 1, Duration);
        var expiry = Now + Duration;

        Assert.That(job.TakeOver("worker-2", "2-0", expiry.AddTicks(-1), Duration).IsFailed, Is.True);
        Assert.That(job.Renew(previous, expiry).IsFailed, Is.True);
        Assert.That(job.Succeed(previous, expiry).IsFailed, Is.True);
        Assert.That(job.Fail(previous, expiry, ErrorCodes.Job.ProcessingFailed).IsFailed, Is.True);

        Assert.That(job.TakeOver("worker-1", "2-0", expiry, Duration * 2).IsSuccess, Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(job.JobId, Is.EqualTo(previous.JobId));
            Assert.That(job.Key, Is.EqualTo(Delivery.Key));
            Assert.That(job.Attempt, Is.EqualTo(2));
            Assert.That(job.StartedAt, Is.EqualTo(Now));
            Assert.That(job.HeartbeatAt, Is.EqualTo(expiry));
            Assert.That(job.LeaseExpiresAt, Is.EqualTo(expiry + Duration * 2));
            Assert.That(job.Delivery.SourceMessageId, Is.EqualTo("2-0"));
        });

        var next = new JobLease(job.JobId, 2, Duration * 2);
        var stale = next with { Attempt = 1 };
        Assert.That(job.Renew(stale, expiry).IsFailed, Is.True);
        Assert.That(job.Fail(stale, expiry, ErrorCodes.Job.ProcessingFailed).IsFailed, Is.True);
        Assert.That(job.Succeed(stale, expiry).Errors.Single().Metadata["ErrorCode"], Is.EqualTo(ErrorCodes.Job.LeaseLost));
        Assert.That(job.Succeed(next with { JobId = Guid.CreateVersion7() }, expiry).IsFailed, Is.True);
        Assert.That(job.Succeed(next, expiry, "{}").IsSuccess, Is.True);
        Assert.That(job.ResultJson, Is.EqualTo("{}"));
        Assert.That(job.LeaseExpiresAt, Is.Null);
        Assert.That(job.Status, Is.EqualTo(JobExecutionStatus.Succeeded));
        Assert.That(job.TakeOver("worker-2", "3-0", expiry + Duration * 3, Duration).IsFailed, Is.True);
        Assert.That(job.Fail(next, expiry, ErrorCodes.Job.ProcessingFailed).IsFailed, Is.True);
    }

    [TestCase("not json")]
    [TestCase("[]")]
    public void Succeed_ShouldRejectInvalidSummaryWithoutCompletingJob(string resultJson)
    {
        var job = Start();
        var lease = job.Lease!.Value;

        Assert.That(job.Succeed(lease, Now, resultJson).IsFailed, Is.True);
        Assert.That(job.Status, Is.EqualTo(JobExecutionStatus.Processing));
        Assert.That(job.Lease, Is.EqualTo(lease));
        Assert.That(job.Succeed(lease, Now, "{}").IsSuccess, Is.True);
        Assert.That(job.Lease, Is.Null);
    }

    [TestCase("")]
    [TestCase("private exception message")]
    [TestCase(ErrorCodes.Job.LeaseLost)]
    [TestCase(ErrorCodes.Job.Duplicate)]
    [TestCase(ErrorCodes.Common.DependencyUnavailable)]
    public void Fail_ShouldLeaveProcessingIntactForInvalidFailure(string errorCode)
    {
        var job = Start();
        var lease = new JobLease(job.JobId, 1, Duration);

        Assert.That(job.Fail(lease, Now, errorCode).IsFailed, Is.True);
        Assert.That(job.Status, Is.EqualTo(JobExecutionStatus.Processing));
        Assert.That(job.FailureId, Is.Null);
        Assert.That(job.LeaseExpiresAt, Is.EqualTo(Now + Duration));
    }

    [Test]
    public void ConfirmDead_ShouldPreserveFirstReceiptAcrossRedelivery()
    {
        var job = Start();
        var lease = new JobLease(job.JobId, 1, Duration);
        var end = Now.AddSeconds(2);

        Assert.That(job.Fail(lease, end, ErrorCodes.Job.SchemaUnsupported).IsSuccess, Is.True);
        var failureId = job.FailureId!.Value;
        Assert.That(failureId.Version, Is.EqualTo(7));
        Assert.That(job.LeaseExpiresAt, Is.Null);
        Assert.That(job.ConfirmDead(job.JobId, 2, failureId, "3-0").IsFailed, Is.True);
        Assert.That(job.ConfirmDead(job.JobId, 1, Guid.CreateVersion7(), "3-0").IsFailed, Is.True);
        Assert.That(job.ConfirmDead(Guid.CreateVersion7(), 1, failureId, "3-0").IsFailed, Is.True);
        Assert.That(job.ConfirmDead(job.JobId, 1, failureId, " ").IsFailed, Is.True);
        Assert.That(job.Status, Is.EqualTo(JobExecutionStatus.Failed));
        Assert.That(job.ConfirmDead(job.JobId, 1, failureId, "3-0").IsSuccess, Is.True);

        var restored = WorkerJobExecution.Reconstitute(3, job.JobId, job.Delivery, job.Status, job.Attempt,
            job.StartedAt, job.HeartbeatAt, job.LeaseExpiresAt, job.CompletedAt,
            job.ResultJson, job.FailureId, job.LastErrorCode, job.DlqMessageId);
        Assert.That(restored.ConfirmDead(job.JobId, 1, failureId, "4-0").IsSuccess, Is.True);
        Assert.That(restored.DlqMessageId, Is.EqualTo("3-0"));
        Assert.That(restored.FailureId, Is.EqualTo(failureId));
        Assert.That(restored.CompletedAt, Is.EqualTo(end));
        Assert.That(restored.LastErrorCode, Is.EqualTo(ErrorCodes.Job.SchemaUnsupported));
        Assert.That(restored.Status, Is.EqualTo(JobExecutionStatus.Dead));
    }

    [Test]
    public void RecordTransactional_ShouldCreateTerminalRowsWithoutLease()
    {
        var delivery = new JobDelivery(new JobExecutionKey(Guid.CreateVersion7(), "notification"),
            "5-0", "notification-1", "FileScanFailed", 1);
        var id = Guid.CreateVersion7(Now);
        var succeeded = WorkerJobExecution.RecordTransactional(delivery, id, Now, Now).Value;
        var failed = WorkerJobExecution.RecordTransactional(delivery, id, Now, Now,
            errorCode: ErrorCodes.Job.HandlerNotFound).Value;

        Assert.That(succeeded.Status, Is.EqualTo(JobExecutionStatus.Succeeded));
        Assert.That(succeeded.FailureId, Is.Null);
        Assert.That(failed.Status, Is.EqualTo(JobExecutionStatus.Failed));
        Assert.That(failed.FailureId, Is.Not.Null);
        foreach (var job in new[] { succeeded, failed })
        {
            Assert.That(job.JobId, Is.EqualTo(id));
            Assert.That(job.LeaseExpiresAt, Is.Null);
            Assert.That(job.CompletedAt, Is.EqualTo(Now));
            Assert.That(job.Attempt, Is.EqualTo(1));
        }
    }

    [Test]
    public void Reconstitute_ShouldRejectInconsistentState()
    {
        var id = Guid.CreateVersion7();
        Assert.That(() => WorkerJobExecution.Reconstitute(1, id, Delivery, JobExecutionStatus.Processing,
            1, Now, Now, null, null, null, null, null, null), Throws.ArgumentException);
        Assert.That(() => WorkerJobExecution.Reconstitute(1, id, Delivery, JobExecutionStatus.Succeeded,
            1, Now, Now, Now + Duration, Now, null, null, null, null), Throws.ArgumentException);
        Assert.That(() => WorkerJobExecution.Reconstitute(1, id, Delivery, JobExecutionStatus.Failed,
            1, Now, Now, null, Now, null, null, ErrorCodes.Job.ProcessingFailed, null), Throws.ArgumentException);
        Assert.That(() => WorkerJobExecution.Reconstitute(1, id, Delivery, JobExecutionStatus.Dead,
            1, Now, Now, null, Now, null, Guid.CreateVersion7(), ErrorCodes.Job.ProcessingFailed, null),
            Throws.ArgumentException);
    }
}
