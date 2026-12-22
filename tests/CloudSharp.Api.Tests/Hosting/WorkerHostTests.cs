using CloudSharp.Api.Hosting;
using CloudSharp.Api.Workers;
using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using NUnit.Framework;
using StackExchange.Redis;

namespace CloudSharp.Api.Tests.Hosting;

[TestFixture]
public sealed class WorkerHostTests
{
    [Test]
    public void CreateBuilder_ShouldLeaveHttpArgumentsToApi()
    {
        Assert.That(WorkerHost.CreateBuilder([]), Is.Null);
        Assert.That(WorkerHost.CreateBuilder(["--urls", "http://localhost:5000"]), Is.Null);
    }

    [TestCase("--worker", typeof(OutboxRelayWorker), typeof(ConsumerGroupWorker))]
    [TestCase("--outbox-relay", typeof(OutboxRelayWorker))]
    [TestCase("--notification-worker", typeof(NotificationWorker))]
    public void CreateBuilder_ShouldRegisterOnlyRequestedWorkers(string mode, params Type[] expected)
    {
        var builder = WorkerHost.CreateBuilder([
            "--ConnectionStrings:PostgreSql=Host=localhost;Database=cloudsharp_test",
            mode, "--ConnectionStrings:Redis", "localhost:6379"
        ])!;

        using var host = builder.Build();
        var workers = builder.Services.Where(s => s.ServiceType == typeof(IHostedService));
        Assert.That(workers.Where(s => s.ImplementationType is not null).Select(s => s.ImplementationType),
            Is.EquivalentTo(expected.Where(type => type != typeof(ConsumerGroupWorker))));
        Assert.That(workers.Count(s => s.ImplementationFactory is not null),
            Is.EqualTo(expected.Count(type => type == typeof(ConsumerGroupWorker))));
        if (mode == "--worker")
        {
            Assert.That(builder.Services.Single(s => s.ServiceType == typeof(IConsumerGroupRunner)).ServiceKey,
                Is.EqualTo(Consumers.Notification));
            Assert.That(builder.Services.Any(s => s.ServiceType == typeof(INotificationConsumer)), Is.False);
        }
        Assert.That(builder.Services.Count(s => s.ServiceType == typeof(IConnectionMultiplexer)), Is.EqualTo(1));
        Assert.That(builder.Services.Count(s => s.ServiceType == typeof(IClock)), Is.EqualTo(1));
        Assert.That(builder.Configuration["ConnectionStrings:Redis"], Is.EqualTo("localhost:6379"));
        Assert.That(host.Services.GetRequiredService<IOptions<HostOptions>>().Value.ServicesStopConcurrently, Is.True);
    }

    [TestCase("Concurrency", "2")]
    [TestCase("LeaseDuration", "00:01:00")]
    [TestCase("Mode", "Leased")]
    [TestCase("ClaimIdle", "00:00:00")]
    [TestCase("ShutdownGrace", "00:00:45")]
    public void Build_ShouldRejectInvalidActiveGroup(string option, string value)
    {
        var builder = WorkerHost.CreateBuilder(["--worker", "--ConnectionStrings:PostgreSql=Host=localhost",
            "--ConnectionStrings:Redis=localhost", $"--Workers:ConsumerGroups:notification:{option}={value}"])!;
        Assert.That(() => builder.Build(), Throws.InvalidOperationException.With.Message.Contains("notification"));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void Build_ShouldRejectMissingOrDuplicateHandler(bool missing)
    {
        var builder = WorkerHost.CreateBuilder(["--worker", "--ConnectionStrings:PostgreSql=Host=localhost",
            "--ConnectionStrings:Redis=localhost"])!;
        var registration = builder.Services.First(s => s.ServiceType == typeof(IJobHandler));
        if (missing) builder.Services.Remove(registration);
        else ((IServiceCollection)builder.Services).Add(registration);
        Assert.That(() => builder.Build(), Throws.InvalidOperationException.With.Message.Contains("handler"));
    }

    [TestCase("--worker", "--outbox-relay")]
    [TestCase("--notification-worker", "--worker")]
    [TestCase("--outbox-relay", "--notification-worker")]
    public void CreateBuilder_ShouldRejectConflictingModes(string first, string second)
    {
        Assert.That(() => WorkerHost.CreateBuilder([first, second]),
            Throws.ArgumentException.With.Message.Contains("Specify only one"));
    }
}
