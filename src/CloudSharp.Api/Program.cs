using CloudSharp.Api.DependencyInjection;
using CloudSharp.Api.Endpoints.Auth;
using CloudSharp.Api.Endpoints.Invites;
using CloudSharp.Api.Endpoints.Spaces;
using CloudSharp.Api.Endpoints.Users;
using CloudSharp.Api.Hosting;
using CloudSharp.Api.Middleware;
using CloudSharp.Api.Observability;
using CloudSharp.Api.OpenApi;
using CloudSharp.Api.Realtime;

if (args.Contains("--outbox-relay", StringComparer.Ordinal))
{
    await OutboxRelayHost.RunAsync(args.Where(a => a != "--outbox-relay").ToArray());
    return;
}

if (args.Contains("--notification-worker", StringComparer.Ordinal))
{
    await NotificationWorkerHost.RunAsync(args.Where(a => a != "--notification-worker").ToArray());
    return;
}

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddOpenApi(options => options.AddOperationTransformer<IdempotencyHeaderOperationTransformer>());
builder.Services.AddInviteCapabilityLogProtection();
builder.Services.AddCloudSharpApplication(builder.Configuration);
builder.Services.AddCloudSharpHttp();
builder.Services.AddDataProtection();
builder.Services.AddSingleton<RealtimeHub>();
builder.Services.AddHostedService(services => services.GetRequiredService<RealtimeHub>());

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseMiddleware<ErrorHandlingMiddleware>();
app.UseStatusCodePages(UnsupportedMediaTypeStatusCodeHandler.HandleAsync);
app.UseMiddleware<InviteCapabilityProtectionMiddleware>();
app.UseHttpsRedirection();
app.UseRouting();
app.UseMiddleware<NoStoreResponseMiddleware>();
app.UseAuthentication();
app.UseAuthorization();

app.MapAuthEndpoints();
app.MapUserEndpoints();
app.MapSpaceEndpoints();
app.MapInviteCapabilityEndpoints();
app.MapEventStream();

app.Run();
