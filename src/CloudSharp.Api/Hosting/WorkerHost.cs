using CloudSharp.Api.DependencyInjection;
using CloudSharp.Api.Workers;
using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence.FileAnalyses;
using CloudSharp.Core.Abstractions.Processing;
using CloudSharp.Core.Abstractions.Storage;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.Messaging;
using CloudSharp.Core.UseCases.FileAnalyses.Dtos;
using CloudSharp.Core.UseCases.FileAnalyses.Recoveries;
using CloudSharp.Core.UseCases.Trash.Dtos;
using CloudSharp.Core.UseCases.Trash.Recoveries;
using CloudSharp.Core.Workers;
using CloudSharp.Infrastructure.Auth.Sessions;
using CloudSharp.Infrastructure.Messaging;
using CloudSharp.Infrastructure.Persistence.DbContext;

namespace CloudSharp.Api.Hosting;

internal static class WorkerHost
{
    private const string Combined = "--worker";
    private const string RelayOnly = "--outbox-relay";
    private const string NotificationOnly = "--notification-worker";

    // 업무 그룹은 저장소, 분석 어댑터와 감사까지 등록돼야 연다. 어댑터 없이 열면 처리기를 만들지 못해 Worker 전체가 시작하지 못한다.
    private static readonly Type[] TrashPorts = [typeof(ITrashFileStorageDeleter)];
    private static readonly Type[] AnalysisPorts =
    [
        typeof(IMalwareScanner), typeof(IMetadataExtractor), typeof(IThumbnailGenerator),
        typeof(IFileAnalysisPreviewKindSelector), typeof(IFileAnalysisAutoTagColorSelector),
        // 악성 탐지를 감사 없이 커밋할 수 없으므로 처리 어댑터와 함께 확인한다.
        typeof(IFileAnalysisAuditWriter),
    ];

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
        if (mode == NotificationOnly)
        {
            builder.Services.AddEventConsumers(builder.Configuration, Consumers.Notification);
            builder.Services.AddWorkerJobServices();
            builder.Services.AddStandaloneNotificationConsumer();
            builder.Services.AddHostedService<NotificationWorker>();
        }
        if (mode == Combined)
        {
            AddWorkerGroups(builder.Services, builder.Configuration);
        }

        return builder;
    }

    /// <summary>
    /// <c>notification</c>과, 업무 포트가 모두 등록된 그룹을 연다. 저장소, 분석 어댑터와 감사는 이 호출보다 먼저 등록한다.
    /// 분석은 계획·검사·메타데이터 세 그룹을 함께 연다. 그룹을 열면 그 업무의 복구 주기도 시작한다.
    /// </summary>
    internal static void AddWorkerGroups(IServiceCollection services, IConfiguration configuration)
    {
        List<string> groups = [Consumers.Notification];
        List<string> missing = [];
        services.AddWorkerJobServices();
        services.AddWorkerRecovery(configuration);
        if (AllRegistered(TrashPorts))
        {
            groups.Add(Consumers.Trash);
            services.AddTrashJobs();
            AddRecoveryWorker<RecoverTrashOperationsCommand, RecoverTrashOperationsResultDto>(
                services, configuration, "Workers:TrashRecovery:Interval");
        }
        if (AllRegistered(AnalysisPorts))
        {
            groups.AddRange([Consumers.FileAnalysis, Consumers.MalwareScan, Consumers.Metadata]);
            services.AddFileAnalysisJobs();
            AddRecoveryWorker<RecoverFileAnalysesCommand, RecoverFileAnalysesResultDto>(
                services, configuration, "Workers:FileAnalysis:Maintenance:Interval");
        }

        services.AddEventConsumers(configuration, [.. groups]);
        AddConsumerWorkers(services, [.. groups]);
        services.AddSingleton(new InactiveWorkerGroups(missing));
        services.AddHostedService<InactiveWorkerGroupsNotice>();

        bool AllRegistered(Type[] ports)
        {
            var absent = ports.Where(port => services.All(service => service.ServiceType != port)).ToArray();
            missing.AddRange(absent.Select(port => port.Name));
            return absent.Length == 0;
        }
    }

    private static void AddRecoveryWorker<TCommand, TResult>(
        IServiceCollection services, IConfiguration configuration, string key) where TCommand : new()
    {
        var interval = configuration.GetValue(key, TimeSpan.FromMinutes(1));
        if (interval < TimeSpan.FromMilliseconds(1) || interval.TotalMilliseconds >= uint.MaxValue)
            throw new InvalidOperationException($"Invalid worker recovery interval '{key}'.");
        services.AddSingleton<IHostedService>(provider => new RecoveryWorker<TCommand, TResult>(interval,
            provider.GetRequiredService<IServiceScopeFactory>(),
            provider.GetRequiredService<ILogger<RecoveryWorker<TCommand, TResult>>>()));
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
