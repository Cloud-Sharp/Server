using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence.Workers;
using CloudSharp.Core.Messaging;
using CloudSharp.Core.UseCases;
using CloudSharp.Core.UseCases.Notifications;
using CloudSharp.Core.UseCases.Notifications.Dtos;
using CloudSharp.Core.UseCases.Notifications.Projections;
using CloudSharp.Core.UseCases.Workers;
using CloudSharp.Core.Workers;
using CloudSharp.Core.Workers.Handlers;
using CloudSharp.Infrastructure.Messaging.OutboxRelay;
using CloudSharp.Infrastructure.Messaging.RedisStreams;
using CloudSharp.Infrastructure.Notifications;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace CloudSharp.Infrastructure.Messaging;

public static class MessagingServiceCollectionExtensions
{
    public static IServiceCollection AddOutboxRelay(this IServiceCollection services)
    {
        services.AddScoped<IOutboxRelay, PostgresOutboxRelay>();
        return services;
    }

    public static IServiceCollection AddEventConsumers(
        this IServiceCollection services, IConfiguration configuration, params string[] activeGroups)
    {
        services.AddSingleton<IRealtimeStream, RedisRealtimeStream>();
        services.AddScoped<INotificationStore, NotificationStore>();
        var groups = activeGroups.ToDictionary(group => group, group =>
        {
            var section = configuration.GetSection($"Workers:ConsumerGroups:{group}");
            var transactional = group == Consumers.Notification;
            return new WorkerJobGroupSettings(
                section.GetValue("Mode", transactional ? JobMode.Transactional : JobMode.Leased),
                section.GetValue("LeaseDuration", TimeSpan.FromSeconds(transactional ? 0 : 60)))
            {
                Concurrency = section.GetValue("Concurrency", 1),
                HeartbeatInterval = section.GetValue("HeartbeatInterval", TimeSpan.FromSeconds(transactional ? 0 : 20)),
                ClaimIdle = section.GetValue("ClaimIdle", TimeSpan.FromSeconds(transactional ? 30 : 90)),
                ShutdownGrace = section.GetValue("ShutdownGrace", TimeSpan.FromSeconds(transactional ? 10 : 30)),
            };
        }, StringComparer.Ordinal);
        services.AddSingleton(new WorkerJobSettings(groups));
        services.AddScoped<IJobHandlerLookup, JobHandlerLookup>();
        services.AddSingleton<IJobHeartbeat, JobHeartbeat>();
        services.AddSingleton<IJobDeliveryAlerts, JobDeliveryAlerts>();
        var grace = configuration.GetValue("Workers:DeliveryGracePeriod", TimeSpan.FromMinutes(1));
        if (grace < TimeSpan.Zero) throw new InvalidOperationException("Negative delivery grace period.");
        services.AddScoped(provider => new JobDeliveryGuard(
            provider.GetRequiredService<IJobDeliveryStatusReader>(),
            provider.GetRequiredService<IJobDeliveryAlerts>(), grace));
        foreach (var (group, options) in groups)
        {
            services.AddKeyedSingleton<IConsumerGroupRunner>(group, (provider, _) =>
                ActivatorUtilities.CreateInstance<ConsumerGroupRunner>(provider, group, options));
        }

        if (groups.ContainsKey(Consumers.Notification))
        {
            foreach (var route in EventCatalog.Routes.Values.Where(r => r.Group == Consumers.Notification))
                services.AddScoped<IJobHandler>(provider => new NotificationJobHandler(route.Name,
                    provider.GetRequiredService<IUseCase<ProjectNotificationsCommand, ProjectNotificationsResultDto>>()));
        }
        return services;
    }

    public static IServiceCollection AddStandaloneNotificationConsumer(this IServiceCollection services)
    {
        services.AddScoped<NotificationJob>();
        services.AddSingleton<INotificationConsumer, NotificationGroupConsumer>();
        return services;
    }

    private sealed class JobHandlerLookup(IEnumerable<IJobHandler> handlers) : IJobHandlerLookup
    {
        private readonly Dictionary<(string, string), IJobHandler> _handlers =
            handlers.ToDictionary(handler => (handler.ConsumerGroup, handler.EventType));

        public IJobHandler? Find(string consumerGroup, string eventType) =>
            _handlers.TryGetValue((consumerGroup, eventType), out var handler)
                ? new AvailabilityAwareJobHandler(handler) : null;
    }
}
