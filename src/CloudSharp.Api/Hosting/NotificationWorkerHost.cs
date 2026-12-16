using CloudSharp.Api.Workers;
using CloudSharp.Core.Common.Time;
using CloudSharp.Infrastructure.Auth.Sessions;
using CloudSharp.Infrastructure.Messaging;
using CloudSharp.Infrastructure.Persistence.DbContext;

namespace CloudSharp.Api.Hosting;

internal static class NotificationWorkerHost
{
    public static async Task RunAsync(string[] args)
    {
        var builder = Host.CreateApplicationBuilder(args);
        builder.Services.AddSingleton<IClock>(new SystemClock(TimeProvider.System));
        builder.Services.AddPostgreSqlPersistence(builder.Configuration);
        builder.Services.AddRedisSessionStore(builder.Configuration);
        builder.Services.AddEventConsumers();
        builder.Services.AddHostedService<NotificationWorker>();
        using var host = builder.Build();
        await host.RunAsync();
    }
}
