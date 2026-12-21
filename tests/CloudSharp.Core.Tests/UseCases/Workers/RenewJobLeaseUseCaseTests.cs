using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Workers;
using CloudSharp.Core.UseCases.Workers.Dtos;
using CloudSharp.Core.UseCases.Workers.LeaseRenewals;
using FluentResults;
using NUnit.Framework;
using static CloudSharp.Core.Tests.UseCases.Workers.WorkerJobTestData;

namespace CloudSharp.Core.Tests.UseCases.Workers;

[TestFixture]
public sealed class RenewJobLeaseUseCaseTests
{
    private static readonly JobLease ValidLease = new(JobId, 2, Lease);

    private static IEnumerable<TestCaseData> InvalidLeaseCases()
    {
        yield return new TestCaseData(default(JobLease),
                new[] { "Lease.JobId", "Lease.Attempt", "Lease.Duration" })
            .SetName("default lease");
        yield return new TestCaseData(new JobLease(Guid.Empty, 2, Lease), new[] { "Lease.JobId" })
            .SetName("empty job id");
        yield return new TestCaseData(new JobLease(V4Id, 2, Lease), new[] { "Lease.JobId" })
            .SetName("uuid v4 job id");
        yield return new TestCaseData(new JobLease(JobId, 0, Lease), new[] { "Lease.Attempt" })
            .SetName("zero attempt");
        yield return new TestCaseData(new JobLease(JobId, -1, Lease), new[] { "Lease.Attempt" })
            .SetName("negative attempt");
        yield return new TestCaseData(new JobLease(JobId, 2, TimeSpan.Zero), new[] { "Lease.Duration" })
            .SetName("zero duration");
        yield return new TestCaseData(new JobLease(JobId, 2, TimeSpan.FromSeconds(-1)), new[] { "Lease.Duration" })
            .SetName("negative duration");
        yield return new TestCaseData(new JobLease(JobId, 2, TimeSpan.MaxValue), new[] { "Lease.Duration" })
            .SetName("max duration");
    }

    [TestCaseSource(nameof(InvalidLeaseCases))]
    [Property("CaseId", "WK-03-01")]
    public async Task ExecuteAsync_ShouldRejectInvalidLeaseWithoutDependencies(JobLease lease, string[] fields)
    {
        var harness = new WorkerJobTestHarness();

        var result = await harness.RenewJobLease.ExecuteAsync(new RenewJobLeaseCommand(lease));

        WorkerJobAssertions.AssertValidationFailure(result, fields);
        harness.AssertNoDependencyCalls();
    }

    [Test]
    [Property("CaseId", "WK-03-02")]
    public async Task ExecuteAsync_ShouldCommitConditionalRenewalAndReturnRenewed()
    {
        var harness = new WorkerJobTestHarness();
        harness.Repository.EnqueueRenew(true);
        using var cancellation = new CancellationTokenSource();

        var result = await harness.RenewJobLease.ExecuteAsync(
            new RenewJobLeaseCommand(ValidLease), cancellation.Token);

        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value, Is.EqualTo(RenewJobLeaseResultDto.Renewed));
        var renew = harness.Repository.RenewCalls.Single();
        Assert.Multiple(() =>
        {
            Assert.That(renew.Lease, Is.EqualTo(ValidLease));
            Assert.That(renew.Token, Is.EqualTo(cancellation.Token));
            Assert.That(renew.TransactionId, Is.EqualTo(1));
            Assert.That(harness.Transactions.CommitCount, Is.EqualTo(1));
            Assert.That(harness.Transactions.RollbackCount, Is.Zero);
            Assert.That(harness.Transactions.TransactionCount, Is.EqualTo(1));
            Assert.That(harness.Repository.ReadCalls, Is.Empty);
            Assert.That(harness.Repository.LockReadCalls, Is.Empty);
            Assert.That(harness.Repository.StageCalls, Is.Empty);
            Assert.That(harness.Repository.AcquireCalls, Is.Empty);
            Assert.That(harness.Repository.FinishCalls, Is.Empty);
            Assert.That(harness.Repository.ConfirmCalls, Is.Empty);
        });
        WorkerJobAssertions.AssertOrdered(harness.Log.Entries,
            "transaction.begin:1", "tx1:repo.renew", "transaction.commit:1");
    }

    [Test]
    [Property("CaseId", "WK-03-03")]
    public async Task ExecuteAsync_ShouldReturnLeaseLostWhenRenewalAffectsNoRows()
    {
        var harness = new WorkerJobTestHarness();
        harness.Repository.EnqueueRenew(false);

        var result = await harness.RenewJobLease.ExecuteAsync(new RenewJobLeaseCommand(ValidLease));

        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value, Is.EqualTo(RenewJobLeaseResultDto.LeaseLost));
        Assert.Multiple(() =>
        {
            Assert.That(harness.Repository.RenewCalls, Has.Count.EqualTo(1));
            Assert.That(harness.Repository.RenewCalls[0].Lease, Is.EqualTo(ValidLease));
            Assert.That(harness.Transactions.CommitCount, Is.EqualTo(1));
            Assert.That(harness.Transactions.RollbackCount, Is.Zero);
            Assert.That(harness.Repository.ReadCalls, Is.Empty);
        });
    }

    private static IEnumerable<TestCaseData> RenewalFailureCases()
    {
        yield return new TestCaseData("renew-failure").SetName("Repository failure");
        yield return new TestCaseData("commit-failure").SetName("Commit failure");
    }

    [TestCaseSource(nameof(RenewalFailureCases))]
    [Property("CaseId", "WK-03-04")]
    public async Task ExecuteAsync_ShouldPropagateRenewalAndCommitFailures(string label)
    {
        var harness = new WorkerJobTestHarness();
        var error = CommonError.DependencyUnavailable();
        if (label == "renew-failure")
        {
            harness.Repository.EnqueueRenewFailure(error);
        }
        else
        {
            harness.Repository.EnqueueRenew(true);
            harness.Transactions.CommitFailureFactory = id => id == 1 ? error : null;
        }

        var result = await harness.RenewJobLease.ExecuteAsync(new RenewJobLeaseCommand(ValidLease));

        WorkerJobAssertions.AssertFailure(result, error);
        Assert.Multiple(() =>
        {
            Assert.That(harness.Repository.RenewCalls, Has.Count.EqualTo(1));
            Assert.That(harness.Repository.RenewCalls[0].Lease, Is.EqualTo(ValidLease));
            Assert.That(harness.Transactions.TransactionCount, Is.EqualTo(1));
            Assert.That(harness.Transactions.CommitCount, Is.Zero);
        });
        if (label == "renew-failure")
        {
            Assert.Multiple(() =>
            {
                Assert.That(harness.Transactions.RollbackCount, Is.EqualTo(1));
                Assert.That(harness.Transactions.CommitFailureCount, Is.Zero);
            });
        }
        else
        {
            Assert.Multiple(() =>
            {
                Assert.That(harness.Transactions.RollbackCount, Is.Zero);
                Assert.That(harness.Transactions.CommitFailureCount, Is.EqualTo(1));
            });
        }
    }

    [Test]
    [Property("CaseId", "WK-03-05")]
    public async Task ExecuteAsync_ShouldPropagateCancellationDuringRenewal()
    {
        var harness = new WorkerJobTestHarness();
        using var cancellation = new CancellationTokenSource();
        var observedToken = CancellationToken.None;
        harness.Repository.RenewHandler = (lease, token) =>
        {
            observedToken = token;
            cancellation.Cancel();
            token.ThrowIfCancellationRequested();
            return Task.FromResult(Result.Ok(true));
        };

        Assert.That(
            async () => await harness.RenewJobLease.ExecuteAsync(
                new RenewJobLeaseCommand(ValidLease), cancellation.Token),
            Throws.InstanceOf<OperationCanceledException>());
        Assert.Multiple(() =>
        {
            Assert.That(harness.Repository.RenewCalls, Has.Count.EqualTo(1));
            Assert.That(harness.Repository.RenewCalls[0].Lease, Is.EqualTo(ValidLease));
            Assert.That(observedToken, Is.EqualTo(cancellation.Token));
            Assert.That(observedToken.IsCancellationRequested, Is.True);
            Assert.That(harness.Transactions.RollbackCount, Is.EqualTo(1));
            Assert.That(harness.Transactions.CommitCount, Is.Zero);
        });
    }
}
