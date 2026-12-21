using CloudSharp.Api.Hosting;
using CloudSharp.Api.Workers;
using CloudSharp.Core.Common.Time;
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

    [TestCase("--worker", typeof(OutboxRelayWorker), typeof(NotificationWorker))]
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
        Assert.That(workers.Select(s => s.ImplementationType), Is.EquivalentTo(expected));
        Assert.That(builder.Services.Count(s => s.ServiceType == typeof(IConnectionMultiplexer)), Is.EqualTo(1));
        Assert.That(builder.Services.Count(s => s.ServiceType == typeof(IClock)), Is.EqualTo(1));
        Assert.That(builder.Configuration["ConnectionStrings:Redis"], Is.EqualTo("localhost:6379"));
        Assert.That(host.Services.GetRequiredService<IOptions<HostOptions>>().Value.ServicesStopConcurrently, Is.True);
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
