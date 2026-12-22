using CloudSharp.Api.DependencyInjection;
using CloudSharp.Api.Workers;
using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.Messaging;
using CloudSharp.Core.UseCases.Workers;
using CloudSharp.Infrastructure.Auth.Sessions;
using CloudSharp.Infrastructure.Messaging;
using CloudSharp.Infrastructure.Persistence.DbContext;

namespace CloudSharp.Api.Hosting;

internal static class WorkerHost
{
    private const string Combined = "--worker";
    private const string RelayOnly = "--outbox-relay";
    private const string NotificationOnly = "--notification-worker";

    /// <summary>Worker 실행 옵션이 없으면 기본 HTTP 호스트에 인자를 그대로 넘긴다.</summary>
    public static HostApplicationBuilder? CreateBuilder(string[] args)
    {
        var modes = args.Where(arg => arg is Combined or RelayOnly or NotificationOnly).Distinct().ToArray();
        if (modes.Length == 0)
        {
            return null;
        }
        if (modes.Length > 1)
        {
            throw new ArgumentException($"Specify only one of {Combined}, {RelayOnly} or {NotificationOnly}.", nameof(args));
        }

        var mode = modes[0];
        var builder = Host.CreateApplicationBuilder(args.Where(arg => arg != mode).ToArray());
        builder.Services.Configure<HostOptions>(options =>
        {
            options.ServicesStopConcurrently = true;
            if (builder.Configuration["shutdownTimeoutSeconds"] is null)
                options.ShutdownTimeout = TimeSpan.FromSeconds(45);
        });
        builder.Services.AddSingleton<IClock>(new SystemClock(TimeProvider.System));
        builder.Services.AddPostgreSqlPersistence(builder.Configuration);
        builder.Services.AddRedisSessionStore(builder.Configuration);

        if (mode is Combined or RelayOnly)
        {
            builder.Services.AddOutboxRelay();
            builder.Services.AddHostedService<OutboxRelayWorker>();
        }
        if (mode is Combined or NotificationOnly)
        {
            string[] groups = [Consumers.Notification];
            builder.Services.AddEventConsumers(builder.Configuration, groups);
            builder.Services.AddWorkerJobServices();
            if (mode == NotificationOnly)
            {
                builder.Services.AddStandaloneNotificationConsumer();
                builder.Services.AddHostedService<NotificationWorker>();
            }
            else
            {
                builder.Services.AddWorkerRecovery(builder.Configuration);
                AddConsumerWorkers(builder.Services, groups);
            }
        }

        return builder;
    }

    internal static void AddConsumerWorkers(IServiceCollection services, params string[] groups)
    {
        services.AddOptions<HostOptions>().Validate<IServiceScopeFactory>((options, factory) =>
        {
            using var scope = factory.CreateScope();
            JobRegistrationPolicy.Validate(scope.ServiceProvider.GetRequiredService<WorkerJobSettings>(),
                scope.ServiceProvider.GetServices<IJobHandler>(), options.ShutdownTimeout);
            return true;
        });
        foreach (var group in groups)
            services.AddSingleton<IHostedService>(provider => new ConsumerGroupWorker(
                provider.GetRequiredKeyedService<IConsumerGroupRunner>(group),
                provider.GetRequiredService<ILogger<ConsumerGroupWorker>>()));
    }
}
