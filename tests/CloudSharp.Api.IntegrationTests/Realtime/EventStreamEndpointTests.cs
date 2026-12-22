using System.Net;
using System.Net.Http.Headers;
using CloudSharp.Api.IntegrationTests.Spaces;
using CloudSharp.Api.IntegrationTests.TestHost;
using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Domain.Common.Event;
using CloudSharp.Core.Domain.Files.Event;
using CloudSharp.Core.Domain.Memberships;
using CloudSharp.Core.Domain.Memberships.Event;
using CloudSharp.Core.Domain.Mounts.Event;
using CloudSharp.Core.Domain.TrashOperations.Event;
using CloudSharp.Core.Domain.Users;
using CloudSharp.Core.Messaging;
using CloudSharp.Core.UseCases.Notifications;
using CloudSharp.Infrastructure.Messaging;
using CloudSharp.Infrastructure.Messaging.RedisStreams;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace CloudSharp.Api.IntegrationTests.Realtime;

[TestFixture]
[Category("ApiIntegration")]
[NonParallelizable]
public sealed partial class EventStreamEndpointTests : SpaceIntegrationTestBase
{
    private const string Path = "/api/v2/events/stream";

    // Redis 재시작은 다른 픽스처의 연결과 데이터를 건드리지 않는다.
    internal override Task<ApiIntegrationEnvironment> StartEnvironmentAsync() =>
        ApiIntegrationEnvironment.StartAsync(new ApiIntegrationEnvironmentOptions
        {
            BindRedisPort = true,
            ConfigureTestServices = (services, _) =>
            {
                services.AddOutboxRelay();
                services.AddScoped<LeaseHandoff>();
                services.ConfigureDbContext<AppDbContext>((sp, options) =>
                    options.AddInterceptors(sp.GetRequiredService<LeaseHandoff>()));
            },
        });

    internal override ValueTask DisposeEnvironmentAsync() => Environment.DisposeAsync();

    [Test]
    public async Task GetStream_ShouldRequireSession()
    {
        using var response = await Api.Http.GetAsync(Path);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task GetStream_ShouldReplayOnlyNewNotificationsForTheSessionUser()
    {
        var first = await RegisterAsync(TestData.NewRegistration());
        var second = await RegisterAsync(TestData.NewRegistration());
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var ct = timeout.Token;
        var space = Guid.CreateVersion7();
        var mount = Guid.CreateVersion7();
        var purged = new TreePurged(Guid.CreateVersion7(), space, mount, first.User.UserPublicId, Clock.UtcNow);
        await ProjectAsync(purged, ct);
        await ProjectAsync(purged, ct);
        string cursor;
        using (var response = await OpenAsync(first, null, ct))
        using (var reader = new StreamReader(await response.Content.ReadAsStreamAsync(ct)))
        {
            var frame = await ReadEventAsync(reader, ct);
            Assert.That(frame, Does.Contain("event: notification.created").And.Contain("TREE_PURGED"));
            Assert.That(frame, Does.StartWith("id: "));
            cursor = frame.Split('\n')[0][4..];
        }

        await ProjectAsync(new TreePurged(Guid.CreateVersion7(), space, mount, second.User.UserPublicId, Clock.UtcNow), ct);
        await ProjectAsync(new FileMalwareReleased(Guid.CreateVersion7(), 3, space, mount,
            first.User.UserPublicId, Clock.UtcNow), ct);
        using (var response = await OpenAsync(first, cursor, ct))
        using (var reader = new StreamReader(await response.Content.ReadAsStreamAsync(ct)))
        {
            Assert.That(await ReadEventAsync(reader, ct), Does.Contain("FILE_MALWARE_RELEASED"));
        }
        using (var response = await OpenAsync(second, cursor, ct))
        using (var reader = new StreamReader(await response.Content.ReadAsStreamAsync(ct)))
        {
            Assert.That(await ReadEventAsync(reader, ct), Does.Contain("event: stream.reset"));
        }
    }

    [Test]
    public async Task Detection_ShouldNotifyUploaderOwnerAndActiveAdminsOnce()
    {
        var owner = await RegisterSpaceUserAsync();
        var admin = await RegisterSpaceUserAsync();
        var suspended = await RegisterSpaceUserAsync();
        var uploader = await RegisterSpaceUserAsync();
        var space = await SeedSpaceAsync(owner);
        await SeedMembershipAsync(space, admin, owner, SpaceMembershipStatus.Active, SpaceRoleSystemKey.Admin);
        await SeedMembershipAsync(space, suspended, owner, SpaceMembershipStatus.Suspended, SpaceRoleSystemKey.Admin);
        await ChangeSystemRoleAsync(owner.PublicId, SystemRole.SystemAdmin);
        var source = new FileMalwareDetected(Guid.CreateVersion7(), 2, space.PublicId,
            Guid.CreateVersion7(), uploader.PublicId, Clock.UtcNow);
        await ProjectAsync(source, CancellationToken.None);
        await ChangeSystemRoleAsync(suspended.PublicId, SystemRole.SystemAdmin);
        await ProjectAsync(source, CancellationToken.None);

        await using var scope = Environment.Factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var recipients = await context.Notifications.Where(n => n.SourceEventId == source.EventId)
            .Select(n => n.RecipientUserId).ToArrayAsync();
        Assert.That(recipients, Is.EquivalentTo(new[] { owner.Id, admin.Id, uploader.Id }));
    }

    [Test]
    public async Task GetStream_ShouldHideUnrelatedAndRestrictedMountsAndPollTheInbox()
    {
        var session = await RegisterAsync(TestData.NewRegistration());
        var owner = await RegisterSpaceUserAsync();
        var space = await SeedSpaceAsync(owner);
        var other = await SeedSpaceAsync(owner, "Other");
        var user = new SpaceTestUser(session.User.UserPublicId, await GetUserIdAsync(session.User.UserPublicId),
            session.AccessToken);
        await SeedMembershipAsync(space, user, owner);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var ct = timeout.Token;
        using var response = await OpenAsync(session, null, ct);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(ct));
        var mount = Guid.CreateVersion7();
        await ProjectAsync(new MountPermissionsChanged(mount, 2, other.PublicId, Clock.UtcNow), ct);
        await ProjectAsync(new MountPermissionsChanged(mount, 3, space.PublicId, Clock.UtcNow), ct);
        var signal = await ReadEventAsync(reader, ct);
        Assert.That(signal, Does.Contain("event: mounts.changed").And.Contain(space.PublicId.ToString()));
        Assert.That(signal, Does.Not.Contain("id: ").And.Not.Contain(mount.ToString()));
        await ProjectAsync(new TreePurged(Guid.CreateVersion7(), space.PublicId, mount, user.PublicId, Clock.UtcNow), ct);
        var notification = await ReadEventAsync(reader, ct);
        Assert.That(notification, Does.StartWith("id: ").And.Contain("notification.created").And.Contain("TREE_PURGED"));
    }

    [Test]
    public async Task FileScanFailed_ShouldNotifyOnlySystemAdmins()
    {
        var admin = (await RegisterAsync(TestData.NewRegistration())).User.UserPublicId;
        var member = (await RegisterAsync(TestData.NewRegistration())).User.UserPublicId;
        await ChangeSystemRoleAsync(admin, SystemRole.SystemAdmin);
        await ProjectAsync(new FileScanFailed(Guid.CreateVersion7(), 2, Guid.CreateVersion7(),
            Guid.CreateVersion7(), Clock.UtcNow), CancellationToken.None);

        await using var scope = Environment.Factory.Services.CreateAsyncScope();
        var inbox = scope.ServiceProvider.GetRequiredService<INotificationStore>();
        var received = await inbox.ReadAfterAsync(await GetUserIdAsync(admin), 0, Clock.UtcNow, 10, CancellationToken.None);
        var other = await inbox.ReadAfterAsync(await GetUserIdAsync(member), 0, Clock.UtcNow, 10, CancellationToken.None);
        Assert.That(received.Value.Single().Type, Is.EqualTo("FILE_SCAN_FAILED"));
        Assert.That(other.Value, Is.Empty);
    }

    [Test]
    public async Task GetStream_ShouldResumeAfterRedisRestartAndResetWhenTheCheckpointIsLost()
    {
        var session = await RegisterAsync(TestData.NewRegistration());
        var user = session.User.UserPublicId;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(80));
        var ct = timeout.Token;
        using var response = await OpenAsync(session, null, ct);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(ct));
        var db = Environment.TestRedis.GetDatabase();

        async Task SendAsync(Guid space, Guid target)
        {
            var removed = new SpaceMemberRemoved(Guid.CreateVersion7(), 2, space, target, Clock.UtcNow);
            await db.StreamAddAsync(EventStreamCodec.Stream, EventStreamCodec.Field,
                EventStreamCodec.Encode(EventCatalog.Map(removed)!.Message));
        }

        var first = Guid.CreateVersion7();
        await SendAsync(Guid.CreateVersion7(), Guid.CreateVersion7());
        await SendAsync(first, user);
        var frame = await ReadEventAsync(reader, ct);
        Assert.That(frame, Does.Contain("event: space.access.changed").And.Contain(first.ToString()));
        Assert.That(frame, Does.Not.Contain("id: ").And.Not.Contain(user.ToString()));

        await Environment.StopRedisAsync(save: true);
        try
        {
            await Environment.WaitForAppRedisConnectionAsync(false, TimeSpan.FromSeconds(20));
        }
        finally
        {
            await Environment.StartRedisAsync();
        }

        var next = Guid.CreateVersion7();
        await SendAsync(next, user);
        Assert.That(await ReadEventAsync(reader, ct), Does.Contain(next.ToString()));
        await db.KeyDeleteAsync(EventStreamCodec.Stream);
        var reset = await ReadEventAsync(reader, ct);
        Assert.That(reset, Does.Contain("event: realtime.reset").And.Not.Contain("id: "));
    }

    [Test]
    public async Task NotificationGroup_ShouldQuarantineUnsupportedVersionOnlyOnceAndAckDuplicates()
    {
        var db = Environment.TestRedis.GetDatabase();
        var consumer = Environment.Factory.Services.GetRequiredKeyedService<IConsumerGroupRunner>(Consumers.Notification);
        var source = new TreePurged(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(),
            Guid.CreateVersion7(), Clock.UtcNow);
        var raw = EventStreamCodec.Encode(EventCatalog.Map(source)!.Message)
            .Replace("\"eventVersion\":1", "\"eventVersion\":2", StringComparison.Ordinal);
        for (var i = 0; i < 2; i++)
        {
            await db.StreamAddAsync(EventStreamCodec.Stream, EventStreamCodec.Field, raw);
            Assert.That(await consumer.ConsumeAsync(CancellationToken.None), Is.EqualTo(1));
        }

        await using var scope = Environment.Factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var job = await context.WorkerJobExecutions.SingleAsync(j => j.SourceEventId == source.EventId);
        Assert.That(job.Status, Is.EqualTo(WorkerExecutionStatus.Dead));
        Assert.That(job.LastErrorCode, Is.EqualTo("JOB_SCHEMA_UNSUPPORTED"));
        var failures = await db.StreamRangeAsync(NotificationGroupConsumer.DeadLetters);
        Assert.That(failures.Single().Id.ToString(), Is.EqualTo(job.DlqMessageId));
        Assert.That(failures[0]["failure"].ToString(), Does.Contain(job.FailureId!.Value.ToString()));
        Assert.That((await db.StreamPendingAsync(EventStreamCodec.Stream, Consumers.Notification)).PendingMessageCount,
            Is.Zero);
    }

    private async Task ProjectAsync(DomainEvent source, CancellationToken ct)
    {
        var db = Environment.TestRedis.GetDatabase();
        await db.StreamAddAsync(EventStreamCodec.Stream, EventStreamCodec.Field,
            EventStreamCodec.Encode(EventCatalog.Map(source)!.Message));
        var consumer = Environment.Factory.Services.GetRequiredKeyedService<IConsumerGroupRunner>(Consumers.Notification);
        Assert.That(await consumer.ConsumeAsync(ct), Is.GreaterThan(0));
    }

    private async Task<HttpResponseMessage> OpenAsync(AuthSessionWireResponse session, string? cursor, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        if (cursor is not null)
        {
            request.Headers.Add("Last-Event-ID", cursor);
        }
        var response = await Api.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(response.Content.Headers.ContentType?.MediaType, Is.EqualTo("text/event-stream"));
        return response;
    }

    private static async Task<string> ReadEventAsync(StreamReader reader, CancellationToken ct)
    {
        var lines = new List<string>();
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            if (line.Length == 0 && lines.Count > 0)
            {
                return string.Join('\n', lines);
            }
            if (line.Length > 0 && line[0] != ':')
            {
                lines.Add(line);
            }
        }
        throw new EndOfStreamException("SSE connection ended before the next event.");
    }
}
