using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Messaging;
using CloudSharp.Core.Tests.UseCases.Workers;
using CloudSharp.Core.Workers;
using CloudSharp.Core.Workers.Handlers;
using NUnit.Framework;

namespace CloudSharp.Core.Tests.Workers;

public sealed class JobRegistrationPolicyTests
{
    private static readonly TimeSpan Shutdown = TimeSpan.FromSeconds(45);
    private static readonly WorkerJobGroupSettings Leased = new(JobMode.Leased, TimeSpan.FromSeconds(60))
    {
        HeartbeatInterval = TimeSpan.FromSeconds(20),
        ClaimIdle = TimeSpan.FromSeconds(90),
        ShutdownGrace = TimeSpan.FromSeconds(30),
    };

    [Test]
    public void Validate_ShouldRequireCompleteAnalysisGroupsAndOnlyTwoExecutionHandlers()
    {
        var groups = new Dictionary<string, WorkerJobGroupSettings> { [Consumers.FileAnalysis] = Leased };
        var settings = new WorkerJobSettings(groups);
        var log = new InvocationLog();
        var handlers = new List<IJobHandler>
        {
            new RecordingJobHandler(log, Consumers.FileAnalysis, "FileCreated"),
            new RecordingJobHandler(log, Consumers.FileAnalysis, "MalwareScanDisabled"),
        };
        Assert.That(() => JobRegistrationPolicy.Validate(settings, handlers, Shutdown), Throws.InvalidOperationException);
        groups.Add(Consumers.Metadata, Leased);
        groups.Add(Consumers.MalwareScan, Leased);
        handlers.Add(new RecordingJobHandler(log, Consumers.Metadata, "FileAnalysisPlanned"));
        Assert.That(() => JobRegistrationPolicy.Validate(settings, handlers, Shutdown), Throws.InvalidOperationException);
        handlers.Add(new RecordingJobHandler(log, Consumers.MalwareScan, "FileAnalysisPlanned"));
        Assert.That(() => JobRegistrationPolicy.Validate(settings, handlers, Shutdown), Throws.Nothing);
        handlers.Add(new RecordingJobHandler(log, Consumers.FileAnalysis, "FileAnalysisPlanned"));
        Assert.That(() => JobRegistrationPolicy.Validate(settings, handlers, Shutdown), Throws.InvalidOperationException);
    }

    [TestCase(21, 90, 1, 1, JobMode.Leased)]
    [TestCase(20, 60, 1, 1, JobMode.Leased)]
    [TestCase(20, 90, 0, 1, JobMode.Leased)]
    [TestCase(20, 90, 1, 2, JobMode.Leased)]
    [TestCase(20, 90, 1, 1, JobMode.Transactional)]
    public void Validate_ShouldRejectInvalidTimingOrHandler(
        int interval, int idle, int version, int supported, JobMode mode)
    {
        var settings = new WorkerJobSettings(new Dictionary<string, WorkerJobGroupSettings>
        {
            [Consumers.Trash] = Leased with
            {
                HeartbeatInterval = TimeSpan.FromSeconds(interval), ClaimIdle = TimeSpan.FromSeconds(idle),
            },
        });
        var handler = new RecordingJobHandler(new(), Consumers.Trash, "TrashOperationRequested", mode, version, supported);
        Assert.That(() => JobRegistrationPolicy.Validate(settings, [handler], Shutdown), Throws.InvalidOperationException);
    }
}
