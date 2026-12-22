using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using CloudSharp.Api.Auth.Authentication;
using CloudSharp.Api.Auth.CurrentUser;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.Messaging;
using CloudSharp.Core.UseCases.Auth.Authentication;
using CloudSharp.Core.UseCases.Notifications;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.Features;

namespace CloudSharp.Api.Realtime;

internal static class EventStreamEndpoint
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static void MapEventStream(this IEndpointRouteBuilder app) =>
        app.MapGet("/api/v2/events/stream", StreamAsync)
            .RequireAuthorization(SessionAuthenticationDefaults.UserSessionOnlyPolicy)
            .Produces(StatusCodes.Status200OK, contentType: "text/event-stream");

    private static async Task StreamAsync(
        HttpContext context, ICurrentActorAccessor accessor, RealtimeHub hub, RealtimePolicy policy,
        INotificationStore inbox, IDataProtectionProvider protection, IClock clock,
        AuthenticateSessionUseCase authenticate, CancellationToken ct)
    {
        if (accessor.CurrentActor is not { } actor || accessor.SessionTokenHash is not { } hash)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        var cursor = protection.CreateProtector("cloudsharp.notifications.v1", actor.UserPublicId.ToString("N"));
        var raw = context.Request.Headers["Last-Event-ID"].ToString();
        var position = Open(raw, cursor);
        using var subscription = hub.Subscribe();
        await subscription.Ready.Task.WaitAsync(ct);
        var response = context.Response;
        response.ContentType = "text/event-stream";
        response.Headers.CacheControl = "no-store";
        response.Headers["X-Accel-Buffering"] = "no";
        context.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        if (position is > 0)
        {
            var retained = await inbox.ContainsAsync(actor.UserId, position.Value, clock.UtcNow, ct);
            if (retained.IsFailed)
            {
                response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                return;
            }
            if (!retained.Value)
            {
                position = null;
            }
        }
        if (position is null)
        {
            await SendAsync(response, "stream.reset", new { }, null, ct);
            position = 0;
        }
        await response.WriteAsync(": connected\n\n", ct);
        await response.Body.FlushAsync(ct);

        var nextRead = DateTimeOffset.MinValue;
        var heartbeat = DateTimeOffset.UtcNow.AddSeconds(15);
        var reader = subscription.Queue.Reader;
        var pending = reader.WaitToReadAsync(ct).AsTask();
        while (!ct.IsCancellationRequested && !subscription.Closed)
        {
            var now = DateTimeOffset.UtcNow;
            var wait = (nextRead < heartbeat ? nextRead : heartbeat) - now;
            if (wait > TimeSpan.Zero && !pending.IsCompleted)
            {
                await Task.WhenAny(pending, Task.Delay(wait, ct));
            }
            ct.ThrowIfCancellationRequested();
            if (subscription.Closed || pending.IsCompleted && !await pending)
            {
                return;
            }

            if (DateTimeOffset.UtcNow >= heartbeat)
            {
                await response.WriteAsync(": heartbeat\n\n", ct);
                await response.Body.FlushAsync(ct);
                heartbeat = DateTimeOffset.UtcNow.AddSeconds(15);
            }

            // 재연결을 기다리지 않고 폐기·정지·만료를 확인한다.
            var session = await authenticate.ExecuteAsync(new AuthenticateSessionQuery(hash), ct);
            if (session.IsFailed && session.Errors.Any(error =>
                    error.Metadata.TryGetValue(CloudSharpError.ErrorCodeMetadataKey, out var code)
                    && code as string == ErrorCodes.Common.DependencyUnavailable))
            {
                // 세션을 다시 검증할 수 있을 때까지 데이터와 두 커서를 모두 보류한다.
                await Task.Delay(TimeSpan.FromSeconds(1), ct);
                continue;
            }
            if (session.IsFailed || session.Value.SessionId != actor.SessionId
                || session.Value.UserId != actor.UserId)
            {
                return;
            }

            if (DateTimeOffset.UtcNow >= nextRead)
            {
                const int size = 100;
                var page = await inbox.ReadAfterAsync(actor.UserId, position.Value, clock.UtcNow, size, ct);
                if (page.IsFailed)
                {
                    return;
                }
                foreach (var item in page.Value)
                {
                    var id = cursor.Protect(item.Position.ToString(CultureInfo.InvariantCulture));
                    await SendAsync(response, "notification.created",
                        new { notificationPublicId = item.PublicId, item.Type }, id, ct);
                    position = item.Position;
                }
                nextRead = DateTimeOffset.UtcNow.AddSeconds(page.Value.Count == size ? 0 : 2);
            }

            if (pending.IsCompleted)
            {
                if (reader.TryRead(out var message))
                {
                    if (message is null)
                    {
                        await SendAsync(response, "realtime.reset", new { }, null, ct);
                    }
                    else
                    {
                        foreach (var signal in await policy.ResolveAsync(actor, message, ct))
                        {
                            await SendAsync(response, signal.Name,
                                new { signal.SpacePublicId, signal.MountPublicId, signal.FilePublicId }, null, ct);
                        }
                    }
                }
                pending = reader.WaitToReadAsync(ct).AsTask();
            }
        }
    }

    private static long? Open(string value, IDataProtector protector)
    {
        if (value.Length == 0)
        {
            return 0;
        }
        try
        {
            return long.TryParse(protector.Unprotect(value), NumberStyles.None,
                CultureInfo.InvariantCulture, out var parsed) && parsed > 0 ? parsed : null;
        }
        catch (Exception e) when (e is CryptographicException or FormatException)
        {
            return null;
        }
    }

    private static async Task SendAsync(HttpResponse response, string name, object body, string? id, CancellationToken ct)
    {
        var header = id is null ? string.Empty : $"id: {id}\n";
        await response.WriteAsync($"{header}event: {name}\ndata: {JsonSerializer.Serialize(body, Json)}\n\n", ct);
        await response.Body.FlushAsync(ct);
    }
}
