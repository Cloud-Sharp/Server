using CloudSharp.Api.Workers;
using CloudSharp.Infrastructure.Auth.Sessions;
using CloudSharp.Infrastructure.Messaging;
using CloudSharp.Infrastructure.Persistence.DbContext;

namespace CloudSharp.Api.Hosting;

internal static class OutboxRelayHost
{
    public static async Task RunAsync(string[] args)
    {
        var builder = Host.CreateApplicationBuilder(args);
        builder.Services.AddPostgreSqlPersistence(builder.Configuration);
        builder.Services.AddRedisSessionStore(builder.Configuration);
        builder.Services.AddOutboxRelay();
        builder.Services.AddHostedService<OutboxRelayWorker>();
        using var host = builder.Build();
        await host.RunAsync();
    }
}
