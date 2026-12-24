using System.Collections.Concurrent;
using CloudSharp.Api.Hosting;
using CloudSharp.Api.Workers;
using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Observability;
using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Processing;
using CloudSharp.Core.Abstractions.Storage;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.Domain.Common.Event;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.Messaging;
using CloudSharp.Infrastructure.Messaging;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Entities;
using FluentResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NUnit.Framework;
using StackExchange.Redis;
using File = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Worker.IntegrationTests;

public sealed partial class ConsumerGroupTests
{
    private static readonly string[] AllGroups =
        [Consumers.Notification, Consumers.Trash, Consumers.FileAnalysis, Consumers.MalwareScan, Consumers.Metadata];

    /// <summary>
    /// <c>--worker</c>처럼 Relay와 업무 그룹을 한 호스트에 둔다. 외부 어댑터만 대역이고, 나머지는 실제 구성 코드와 저장소다.
    /// </summary>
    private IHost CreateWorkerHost(
        AnalysisAdapters? analysis = null, StorageDeleter? storage = null, bool scanEnabled = true,
        IFileAnalysisAuditAlerts? auditAlerts = null, params (string Key, string Value)[] settings)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        var values = new Dictionary<string, string?>
        {
            ["ConnectionStrings:PostgreSql"] = _postgres.GetConnectionString(),
            ["Workers:ConsumerGroups:notification:ClaimIdle"] = "00:00:01",
            ["Workers:Trash:BatchSize"] = "2",
        };
        foreach (var group in AllGroups.Where(group => group != Consumers.Notification))
        {
            values[$"Workers:ConsumerGroups:{group}:HeartbeatInterval"] = "00:00:00.200";
            values[$"Workers:ConsumerGroups:{group}:LeaseDuration"] = "00:00:02";
            values[$"Workers:ConsumerGroups:{group}:ClaimIdle"] = "00:00:02.500";
            values[$"Workers:ConsumerGroups:{group}:ShutdownGrace"] = "00:00:01";
        }
        foreach (var (key, value) in settings) values[key] = value;
        builder.Configuration.AddInMemoryCollection(values);

        var services = builder.Services;
        services.Configure<HostOptions>(options => options.ServicesStopConcurrently = true);
        services.AddSingleton<IClock>(new SystemClock(TimeProvider.System));
        services.AddSingleton<IConnectionMultiplexer>(_connection);
        services.AddPostgreSqlPersistence(builder.Configuration);
        services.AddOutboxRelay();
        services.AddHostedService<OutboxRelayWorker>();
        analysis ??= new AnalysisAdapters();
        services.AddSingleton<IMalwareScanner>(analysis);
        services.AddSingleton<IMetadataExtractor>(analysis);
        services.AddSingleton<IThumbnailGenerator>(analysis);
        services.AddSingleton<IFileAnalysisPreviewKindSelector>(analysis);
        services.AddSingleton<IFileAnalysisAutoTagColorSelector>(analysis);
        services.AddSingleton<ITrashFileStorageDeleter>(storage ?? new StorageDeleter());
        services.AddSingleton<IMalwareScanPolicyReader>(new ScanPolicy(scanEnabled));
        if (auditAlerts is not null) services.AddSingleton(auditAlerts);
        WorkerHost.AddWorkerGroups(services, builder.Configuration);
        return builder.Build();
    }

    /// <summary>업무 변경이 이벤트를 남기는 것과 같은 경로로 Outbox에 저장한다. 발행은 Relay가 한다.</summary>
    private static async Task PublishAsync(IHost host, params IDomainEvent[] events)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var collector = scope.ServiceProvider.GetRequiredService<IEventCollector>();
        var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var saved = await scope.ServiceProvider.GetRequiredService<ITransactionExecutor>().ExecuteAsync(async ct =>
        {
            foreach (var source in events) collector.Add(source);
            var result = await unit.SaveChangesAsync(ct);
            return result.IsSuccess ? Result.Ok() : Result.Fail(result.Errors);
        });
        Assert.That(saved.IsSuccess, Is.True, saved.ToString());
    }

    /// <summary>모든 이벤트를 발행했고 다섯 그룹이 끝까지 읽고 ACK했으며, 그사이 새 이벤트가 생기지 않았다.</summary>
    private async Task<bool> SettledAsync(IHost host)
    {
        var published = await CountPublishedAsync();
        if (published is null) return false;
        var groups = await Redis.StreamGroupInfoAsync(Stream);
        return groups.Length == AllGroups.Length && groups.All(group => group.PendingMessageCount == 0 && group.Lag == 0)
            && await CountPublishedAsync() == published;

        async Task<int?> CountPublishedAsync()
        {
            await using var scope = host.Services.CreateAsyncScope();
            var statuses = await scope.ServiceProvider.GetRequiredService<AppDbContext>()
                .OutboxEvents.Select(row => row.Status).ToListAsync();
            return statuses.TrueForAll(status => status == OutboxStatus.Published) ? statuses.Count : null;
        }
    }

    private async Task RunUntilSettledAsync(IHost host)
    {
        await host.StartAsync();
        try { await UntilAsync(() => SettledAsync(host)); }
        finally { await host.StopAsync(); }
    }

    private static async Task<T> QueryAsync<T>(IHost host, Func<AppDbContext, Task<T>> query)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    /// <summary>시작을 알리고, 테스트가 풀어 줄 때까지 끝나지 않는 어댑터 호출이다.</summary>
    private sealed class Gate
    {
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Started => _started.Task;
        public void Release() => _released.TrySetResult();

        public Task PassAsync(CancellationToken cancellationToken)
        {
            _started.TrySetResult();
            return _released.Task.WaitAsync(cancellationToken);
        }
    }

    private sealed class ScanPolicy(bool enabled) : IMalwareScanPolicyReader
    {
        public Task<Result<MalwareScanPolicy>> ReadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Ok(MalwareScanPolicy.Default with { Enabled = enabled }));
    }

    /// <summary>검사기·추출기·생성기 대역이다. 기본값은 통과한 이미지이고, 호출한 원문 key를 남긴다.</summary>
    private sealed class AnalysisAdapters : IMalwareScanner, IMetadataExtractor, IThumbnailGenerator,
        IFileAnalysisPreviewKindSelector, IFileAnalysisAutoTagColorSelector
    {
        public ConcurrentQueue<string> Scans { get; } = new();
        public ConcurrentQueue<string> Extractions { get; } = new();
        public ConcurrentQueue<string> Thumbnails { get; } = new();
        public ConcurrentQueue<string> DeletedThumbnails { get; } = new();

        public Func<FileStorageReference, CancellationToken, Task<MalwareScanResult>> Scan { get; init; } =
            (_, _) => Task.FromResult(new MalwareScanResult(MalwareScanVerdict.Passed));

        public Func<FileStorageReference, CancellationToken, Task<MetadataExtractionResult>> Extract { get; init; } =
            (_, _) => Task.FromResult(new MetadataExtractionResult("image", MimeType: "image/png"));

        public async Task<Result<MalwareScanResult>> ScanAsync(
            FileStorageReference source, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            Scans.Enqueue(source.StorageObjectKey);
            return Result.Ok(await Scan(source, cancellationToken));
        }

        public async Task<Result<MetadataExtractionResult>> ExtractAsync(
            FileStorageReference source, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            Extractions.Enqueue(source.StorageObjectKey);
            return Result.Ok(await Extract(source, cancellationToken));
        }

        public Task<Result<ThumbnailGenerationResult>> GenerateAsync(
            FileStorageReference source, Guid filePublicId, Guid analysisPublicId, string previewKind, TimeSpan timeout,
            CancellationToken cancellationToken = default)
        {
            Thumbnails.Enqueue(source.StorageObjectKey);
            return Task.FromResult(Result.Ok(new ThumbnailGenerationResult($"derived/{filePublicId:N}/{analysisPublicId:N}")));
        }

        public Task<Result> DeleteAsync(string storageObjectKey, CancellationToken cancellationToken = default)
        {
            DeletedThumbnails.Enqueue(storageObjectKey);
            return Task.FromResult(Result.Ok());
        }

        public string? Select(MetadataExtractionResult metadata) => metadata.Group == "image" ? "IMAGE" : null;

        public string Select(string magikaGroup) => "#336699";
    }

    private sealed class RecordingAuditAlerts : IFileAnalysisAuditAlerts
    {
        public ConcurrentQueue<(FileAnalysisAuditKind Kind, Guid FilePublicId, Guid AnalysisPublicId)> Alerts { get; } = new();
        public ConcurrentQueue<Guid> UnconfirmedCommits { get; } = new();

        public void Failed(FileAnalysisAuditKind kind, Guid filePublicId, Guid analysisPublicId, string cause) =>
            Alerts.Enqueue((kind, filePublicId, analysisPublicId));

        public void CommitUnconfirmed(FileAnalysisAuditKind kind, Guid filePublicId, Guid analysisPublicId, string cause) =>
            UnconfirmedCommits.Enqueue(analysisPublicId);
    }

    private sealed class StorageDeleter : ITrashFileStorageDeleter
    {
        public ConcurrentQueue<string> Calls { get; } = new();

        public Func<File, Task<Result>> Delete { get; init; } = _ => Task.FromResult(Result.Ok());

        public Task<Result> DeleteAsync(File file, CancellationToken cancellationToken = default)
        {
            Calls.Enqueue(file.StorageObjectKey);
            return Delete(file);
        }
    }
}
