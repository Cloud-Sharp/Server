using CloudSharp.Core.Domain.Workers;
using CloudSharp.Core.Tests.UseCases.Workers;
using CloudSharp.Core.Workers;
using NUnit.Framework;

namespace CloudSharp.Core.Tests.Workers;

[TestFixture]
public sealed partial class WorkerJobPipelineTests
{
    private sealed class AcquiredSlot
    {
        public WorkerJobExecution? Value { get; set; }

        public WorkerJobExecution Require() =>
            Value ?? throw new InvalidOperationException("No acquired execution was produced.");
    }

    private static void EnqueueClaimResponse(WorkerJobTestHarness harness, AcquiredSlot slot) =>
        harness.Repository.EnqueueAcquire(claim => slot.Value = WorkerJobTestData.Acquired(claim));

    private static void EnqueueLeasedStart(WorkerJobTestHarness harness, AcquiredSlot slot)
    {
        harness.Repository.EnqueueRead();
        EnqueueClaimResponse(harness, slot);
    }
}
