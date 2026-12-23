using CloudSharp.Api.Hosting;
using CloudSharp.Api.Workers;
using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence.FileAnalyses;
using CloudSharp.Core.Abstractions.Processing;
using CloudSharp.Core.Abstractions.Storage;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.Messaging;
using CloudSharp.Core.UseCases.Trash.Processing;
using CloudSharp.Core.Workers;
using CloudSharp.Infrastructure.Persistence.DbContext;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using FluentResults;
using NUnit.Framework;
using StackExchange.Redis;
using File = CloudSharp.Core.Domain.Files.File;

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

    [TestCase("--worker", typeof(OutboxRelayWorker), typeof(ConsumerGroupWorker), typeof(InactiveWorkerGroupsNotice))]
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

    private static readonly Type[] AnalysisPorts =
    [
        typeof(IMalwareScanner), typeof(IMetadataExtractor), typeof(IThumbnailGenerator),
        typeof(IFileAnalysisPreviewKindSelector), typeof(IFileAnalysisAutoTagColorSelector),
    ];

    private static IEnumerable<TestCaseData> PortSets()
    {
        string[] analysis = [Consumers.FileAnalysis, Consumers.MalwareScan, Consumers.Metadata];
        yield return new TestCaseData(Array.Empty<Type>(), Array.Empty<string>(), 10, 0)
            .SetName("No adapter opens only notification");
        yield return new TestCaseData(new[] { typeof(ITrashFileStorageDeleter) }, new[] { Consumers.Trash }, 11, 1)
            .SetName("Storage deletion opens trash");
        yield return new TestCaseData(AnalysisPorts, analysis, 14, 1).SetName("All analysis adapters open three groups");
        yield return new TestCaseData(AnalysisPorts[1..], Array.Empty<string>(), 10, 0)
            .SetName("One missing analysis adapter keeps all three groups closed");
        yield return new TestCaseData(AnalysisPorts.Append(typeof(ITrashFileStorageDeleter)).ToArray(),
            analysis.Append(Consumers.Trash).ToArray(), 15, 2).SetName("All adapters open every group");
    }

    [TestCaseSource(nameof(PortSets))]
    public void AddWorkerGroups_ShouldOpenOnlyGroupsWhosePortsAreRegistered(
        Type[] ports, string[] businessGroups, int handlers, int recoveries)
    {
        var services = GroupServices(ports);
        WorkerHost.AddWorkerGroups(services, Configuration());

        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        // 시작 검증은 모든 처리기를 만들어 보므로 업무 유즈케이스의 의존성 누락도 여기서 드러난다.
        Assert.That(() => provider.GetRequiredService<IOptions<HostOptions>>().Value, Throws.Nothing);
        Assert.That(provider.GetRequiredService<WorkerJobSettings>().Groups.Keys,
            Is.EquivalentTo(businessGroups.Append(Consumers.Notification)));
        Assert.That(scope.ServiceProvider.GetServices<IJobHandler>().Count(), Is.EqualTo(handlers));
        Assert.That(services.Count(s => s.ServiceType == typeof(IHostedService) && s.ImplementationFactory is not null),
            Is.EqualTo(businessGroups.Length + 1 + recoveries));
        var expectedMissing = AnalysisPorts.Append(typeof(ITrashFileStorageDeleter)).Except(ports).Select(port => port.Name);
        Assert.That(provider.GetRequiredService<InactiveWorkerGroups>().MissingPorts, Is.EquivalentTo(expectedMissing));
    }

    [Test]
    public void AddWorkerGroups_ShouldKeepAnalysisClosedWithoutTheAuditWriter()
    {
        var services = GroupServices([.. AnalysisPorts, typeof(ITrashFileStorageDeleter)]);
        services.RemoveAll<IFileAnalysisAuditWriter>();
        WorkerHost.AddWorkerGroups(services, Configuration());

        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        Assert.That(() => provider.GetRequiredService<IOptions<HostOptions>>().Value, Throws.Nothing);
        Assert.That(provider.GetRequiredService<WorkerJobSettings>().Groups.Keys,
            Is.EquivalentTo(new[] { Consumers.Notification, Consumers.Trash }));
        Assert.That(scope.ServiceProvider.GetServices<IJobHandler>().Select(handler => handler.ConsumerGroup).Distinct(),
            Is.EquivalentTo(new[] { Consumers.Notification, Consumers.Trash }));
        // notification·trash 소비자와 TR-08 복구만 남고 FA-03 복구는 등록하지 않는다.
        Assert.That(services.Count(s => s.ServiceType == typeof(IHostedService) && s.ImplementationFactory is not null),
            Is.EqualTo(3));
        Assert.That(provider.GetRequiredService<InactiveWorkerGroups>().MissingPorts,
            Is.EqualTo(new[] { nameof(IFileAnalysisAuditWriter) }));
    }

    [Test]
    public void AddWorkerGroups_ShouldGiveTrashTheGroupLeaseAndRecoveryAttempts()
    {
        var configuration = Configuration(
            ("Workers:ConsumerGroups:trash:LeaseDuration", "00:01:15"), ("Workers:TrashRecovery:MaxAttempts", "7"));
        var services = GroupServices([typeof(ITrashFileStorageDeleter)], configuration);
        WorkerHost.AddWorkerGroups(services, configuration);

        using var provider = services.BuildServiceProvider();
        Assert.That(provider.GetRequiredService<TrashProcessingSettings>(),
            Is.EqualTo(new TrashProcessingSettings(TimeSpan.FromSeconds(75), 7)));
    }

    [TestCase("Workers:FileAnalysis:Executors:Metadata:SchemaVersion", "2")]
    [TestCase("Workers:FileAnalysis:ScanCancellationBatchSize", "0")]
    [TestCase("Workers:FileAnalysis:ResultWriteRetryCount", "-1")]
    public void AddWorkerGroups_ShouldRejectInvalidAnalysisSettingsBeforeConsumption(string key, string value)
    {
        var configuration = Configuration((key, value));
        var services = GroupServices(AnalysisPorts, configuration);

        Assert.That(() => WorkerHost.AddWorkerGroups(services, configuration),
            Throws.InvalidOperationException.With.Message.Contains(key));
    }

    [TestCase("Workers:TrashRecovery:Interval", "00:00:00")]
    [TestCase("Workers:FileAnalysis:Maintenance:Interval", "-00:00:01")]
    public void AddWorkerGroups_ShouldRejectInvalidRecoveryInterval(string key, string value)
    {
        var configuration = Configuration((key, value));
        var services = GroupServices([.. AnalysisPorts, typeof(ITrashFileStorageDeleter)], configuration);

        Assert.That(() => WorkerHost.AddWorkerGroups(services, configuration),
            Throws.InvalidOperationException.With.Message.Contains(key));
    }

    private static IConfiguration Configuration(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(x => x.Key, x => (string?)x.Value)
            .Append(new("ConnectionStrings:PostgreSql", "Host=localhost;Database=cloudsharp_test"))).Build();

    /// <summary>등록 여부만 보므로 포트는 호출하지 않는 대역으로 채운다. 종료 제한은 <c>--worker</c>의 기본값이다.</summary>
    private static ServiceCollection GroupServices(Type[] ports, IConfiguration? configuration = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(45));
        services.AddSingleton<IClock>(new SystemClock(TimeProvider.System));
        services.AddPostgreSqlPersistence(configuration ?? Configuration());
        foreach (var port in ports)
        {
            services.AddSingleton(port, new UnusedPorts());
        }

        return services;
    }

    private sealed class UnusedPorts : IMalwareScanner, IMetadataExtractor, IThumbnailGenerator,
        IFileAnalysisPreviewKindSelector, IFileAnalysisAutoTagColorSelector, ITrashFileStorageDeleter
    {
        public Task<Result<MalwareScanResult>> ScanAsync(
            FileStorageReference source, TimeSpan timeout, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<Result<MetadataExtractionResult>> ExtractAsync(
            FileStorageReference source, TimeSpan timeout, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<Result<ThumbnailGenerationResult>> GenerateAsync(
            FileStorageReference source, Guid filePublicId, Guid analysisPublicId, string previewKind, TimeSpan timeout,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<Result> DeleteAsync(string storageObjectKey, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<Result> DeleteAsync(File file, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public string? Select(MetadataExtractionResult metadata) => throw new NotSupportedException();

        public string Select(string magikaGroup) => throw new NotSupportedException();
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
