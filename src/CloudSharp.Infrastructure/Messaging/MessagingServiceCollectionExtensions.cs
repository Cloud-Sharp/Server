using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.UseCases.Notifications;
using CloudSharp.Infrastructure.Messaging.OutboxRelay;
using CloudSharp.Infrastructure.Messaging.RedisStreams;
using CloudSharp.Infrastructure.Notifications;
using Microsoft.Extensions.DependencyInjection;

namespace CloudSharp.Infrastructure.Messaging;

public static class MessagingServiceCollectionExtensions
{
    public static IServiceCollection AddOutboxRelay(this IServiceCollection services)
    {
        services.AddScoped<IOutboxRelay, PostgresOutboxRelay>();
        return services;
    }

    public static IServiceCollection AddEventConsumers(this IServiceCollection services)
    {
        services.AddSingleton<IRealtimeStream, RedisRealtimeStream>();
        services.AddScoped<INotificationStore, NotificationStore>();
        services.AddScoped<NotificationJob>();
        services.AddSingleton<INotificationConsumer, NotificationGroupConsumer>();
        return services;
    }
}
