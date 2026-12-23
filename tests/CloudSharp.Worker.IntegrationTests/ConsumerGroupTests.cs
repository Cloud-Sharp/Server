using CloudSharp.Api.DependencyInjection;
using CloudSharp.Api.Hosting;
using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.Domain.TrashOperations.Event;
using CloudSharp.Core.Messaging;
using CloudSharp.Infrastructure.Messaging;
using CloudSharp.Infrastructure.Messaging.RedisStreams;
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
using Testcontainers.PostgreSql;
using Testcontainers.Redis;

namespace CloudSharp.Worker.IntegrationTests;

[TestFixture, NonParallelizable]
public sealed partial class ConsumerGroupTests
{
    private const string Stream = EventStreamCodec.Stream;
    private const string Dlq = "cloudsharp:events:dlq";
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder().WithImage("postgres:17-alpine").Build();
    private readonly RedisContainer _redis = new RedisBuilder().WithImage("redis:7-alpine").Build();
    private ConnectionMultiplexer _connection = null!;
    private IDatabase Redis => _connection.GetDatabase();
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    [OneTimeSetUp]
    public async Task StartAsync()
    {
        await Task.WhenAll(_postgres.StartAsync(), _redis.StartAsync());
        _connection = await ConnectionMultiplexer.ConnectAsync(_redis.GetConnectionString());
        using var host = CreateHost();
        await using var scope = host.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreatedAsync();
    }

    [OneTimeTearDown]
    public async Task StopAsync()
    {
        if (_connection is not null) await _connection.DisposeAsync();
        await _redis.DisposeAsync();
        await _postgres.DisposeAsync();
    }

    [SetUp]
    public async Task ClearAsync()
    {
        await Redis.KeyDeleteAsync([(RedisKey)Stream, (RedisKey)Dlq]);
        using var host = CreateHost();
        await using var scope = host.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.ExecuteSqlRawAsync(
            "TRUNCATE users, outbox_events, worker_job_executions, notifications, audit_events RESTART IDENTITY CASCADE");
    }

    private IHost CreateHost(TestHandler? handler = null, Action<IServiceCollection>? customize = null)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:PostgreSql"] = _postgres.GetConnectionString(),
            ["Workers:ConsumerGroups:notification:ClaimIdle"] = "00:00:00.100",
            ["Workers:ConsumerGroups:trash:HeartbeatInterval"] = "00:00:00.120",
            ["Workers:ConsumerGroups:trash:LeaseDuration"] = "00:00:01",
            ["Workers:ConsumerGroups:trash:ClaimIdle"] = "00:00:01.200",
            ["Workers:ConsumerGroups:trash:ShutdownGrace"] = "00:00:00.400",
        });
        var services = builder.Services;
        services.Configure<HostOptions>(options => options.ServicesStopConcurrently = true);
        services.AddSingleton<IClock>(new SystemClock(TimeProvider.System));
        services.AddSingleton<IConnectionMultiplexer>(_connection);
        services.AddPostgreSqlPersistence(builder.Configuration);
        string[] groups = [Consumers.Notification, Consumers.Trash];
        services.AddEventConsumers(builder.Configuration, groups);
        services.AddWorkerJobServices();
        services.AddWorkerRecovery(builder.Configuration);
        services.AddSingleton<IJobHandler>(handler ?? new());
        WorkerHost.AddConsumerWorkers(services, groups);
        customize?.Invoke(services);
        return builder.Build();
    }

    private static IConsumerGroupRunner Runner(IHost host, string group = Consumers.Trash) =>
        host.Services.GetRequiredKeyedService<IConsumerGroupRunner>(group);

    private static async Task<WorkerJobExecutionEntity?> JobAsync(IHost host, Guid id, string group = Consumers.Trash)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().WorkerJobExecutions.AsNoTracking()
            .SingleOrDefaultAsync(x => x.SourceEventId == id && x.ConsumerGroup == group);
    }

    private static StreamEvent Trash() =>
        EventCatalog.Map(new TrashOperationRequested(Guid.CreateVersion7(), DateTimeOffset.UtcNow))!.Message;

    private static StreamEvent Notification() =>
        EventCatalog.Map(new TreePurged(Guid.CreateVersion7(), Guid.CreateVersion7(),
            Guid.CreateVersion7(), null, DateTimeOffset.UtcNow))!.Message;

    private Task<RedisValue> SendAsync(StreamEvent message) =>
        Redis.StreamAddAsync(Stream, EventStreamCodec.Field, EventStreamCodec.Encode(message));

    private async Task<int> PendingAsync(string group = Consumers.Trash) =>
        (await Redis.StreamPendingAsync(Stream, group)).PendingMessageCount;

    private static async Task UntilAsync(Func<Task<bool>> condition)
    {
        using var limit = new CancellationTokenSource(Timeout);
        while (!await condition()) await Task.Delay(40, limit.Token);
    }

    private sealed class TestHandler : IJobHandler
    {
        public string ConsumerGroup => Consumers.Trash;
        public string EventType => "TrashOperationRequested";
        public IReadOnlySet<int> SupportedVersions { get; } = new HashSet<int> { 1 };
        public JobMode Mode => JobMode.Leased;
        public int ContractVersion => 1;
        public Func<JobContext, CancellationToken, Task<JobOutcome>> Run { get; set; } =
            (_, _) => Task.FromResult<JobOutcome>(new JobOutcome.Succeeded());

        public async Task<Result<JobOutcome>> HandleAsync(
            JobContext context, StreamEvent message, CancellationToken cancellationToken = default) =>
            Result.Ok(await Run(context, cancellationToken));
    }
}
