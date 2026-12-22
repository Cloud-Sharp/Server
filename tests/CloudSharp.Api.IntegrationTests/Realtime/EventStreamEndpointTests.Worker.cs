using System.Diagnostics;
using CloudSharp.Api.IntegrationTests.Spaces;
using CloudSharp.Api.IntegrationTests.TestHost;
using CloudSharp.Core.Domain.TrashOperations.Event;
using CloudSharp.Core.Messaging;
using CloudSharp.Infrastructure.Messaging.RedisStreams;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace CloudSharp.Api.IntegrationTests.Realtime;

public sealed partial class EventStreamEndpointTests
{
    [Test]
    public async Task Worker_ShouldPublishWhileNotificationProcessingIsBlocked()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var ct = deadline.Token;
        var session = await RegisterAsync(TestData.NewRegistration());
        var target = new SpaceTestUser(session.User.UserPublicId, await GetUserIdAsync(session.User.UserPublicId),
            session.AccessToken);
        var owner = await RegisterSpaceUserAsync();
        var space = await SeedSpaceAsync(owner);
        var membership = await SeedMembershipAsync(space, target, owner);
        var path = MembershipIntegrationTestBase.MembershipPath(space.PublicId, membership.PublicId);
        using var response = await OpenAsync(session, null, ct);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(ct));

        // Worker가 내려간 동안 API가 커밋한 이벤트부터 처리해야 한다.
        using var suspend = await SendSpaceActionAsync(HttpMethod.Post, $"{path}/suspend", owner, "\"v1\"");
        await MembershipIntegrationTestBase.ReadMembershipAsync(suspend);
        await using var scope = Environment.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var original = await db.OutboxEvents.AsNoTracking().SingleAsync(ct);
        Assert.That(original.Status, Is.EqualTo(OutboxStatus.Pending));

        // 전용 테스트 DB에서 실행 이력 조회만 막는다. Relay와 API는 계속 진행할 수 있다.
        await using var barrier = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync("LOCK TABLE worker_job_executions IN ACCESS EXCLUSIVE MODE", ct);
        await WithWorkerAsync(async () =>
        {
            Assert.That(await ReadEventAsync(reader, ct),
                Does.Contain("event: space.access.changed").And.Contain(space.PublicId.ToString()));
            await WaitForNotificationGroupAsync(1, ct);

            using var activate = await SendSpaceActionAsync(HttpMethod.Post, $"{path}/activate", owner, "\"v2\"");
            await MembershipIntegrationTestBase.ReadMembershipAsync(activate);
            Assert.That(await ReadEventAsync(reader, ct), Does.Contain("event: space.access.changed"));
            await barrier.CommitAsync(ct);

            Assert.That(await ReadEventAsync(reader, ct),
                Does.Contain("event: notification.created").And.Contain("SPACE_MEMBER_SUSPENDED"));
            await WaitForNotificationGroupAsync(0, ct);
        });

        Assert.That(await db.OutboxEvents.CountAsync(e => e.Status == OutboxStatus.Published, ct), Is.EqualTo(2));
        var job = await db.WorkerJobExecutions.SingleAsync(ct);
        Assert.That(job.SourceEventId, Is.EqualTo(original.EventId));
        Assert.That(job.ConsumerGroup, Is.EqualTo(Consumers.Notification));
        Assert.That(job.Status, Is.EqualTo(WorkerExecutionStatus.Succeeded));
        Assert.That((await db.Notifications.SingleAsync(ct)).RecipientUserId, Is.EqualTo(target.Id));
    }

    [Test]
    public async Task Worker_ShouldRecoverLostAckWithoutRepeatingCommittedNotification()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var ct = deadline.Token;
        var session = await RegisterAsync(TestData.NewRegistration());
        using var response = await OpenAsync(session, null, ct);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(ct));
        await EnqueueAsync(new TreePurged(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(),
            session.User.UserPublicId, Clock.UtcNow));
        await WithWorkerAsync(async () =>
        {
            Assert.That(await ReadEventAsync(reader, ct), Does.Contain("TREE_PURGED"));
            await WaitForNotificationGroupAsync(0, ct);
        });

        // 커밋 후 ACK가 유실되어 기존 메시지가 인계 가능한 pending으로 남은 상태를 재현한다.
        var redis = Environment.TestRedis.GetDatabase();
        var entry = (await redis.StreamRangeAsync(EventStreamCodec.Stream)).Single();
        await redis.ExecuteAsync("XCLAIM", EventStreamCodec.Stream, Consumers.Notification,
            "stopped", 0, entry.Id, "IDLE", 31_000, "FORCE", "JUSTID");
        await WaitForNotificationGroupAsync(1, ct);
        await WithWorkerAsync(() => WaitForNotificationGroupAsync(0, ct));

        await using var scope = Environment.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.That(await db.Notifications.CountAsync(ct), Is.EqualTo(1));
        Assert.That(await db.WorkerJobExecutions.CountAsync(ct), Is.EqualTo(1));
        Assert.That(await redis.StreamLengthAsync(EventStreamCodec.Stream), Is.EqualTo(1));
    }

    private async Task WaitForNotificationGroupAsync(int pending, CancellationToken ct)
    {
        var redis = Environment.TestRedis.GetDatabase();
        while (!(await redis.StreamGroupInfoAsync(EventStreamCodec.Stream).WaitAsync(ct))
               .Any(g => g.Name == Consumers.Notification && g.PendingMessageCount == pending && g.Lag == 0))
        {
            await Task.Delay(50, ct);
        }
    }

    private async Task WithWorkerAsync(Func<Task> scenario)
    {
        var configuration = Environment.Factory.Services.GetRequiredService<IConfiguration>();
        var start = new ProcessStartInfo("dotnet")
        {
            ArgumentList = { typeof(Program).Assembly.Location, "--worker" },
            WorkingDirectory = AppContext.BaseDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            Environment =
            {
                ["DOTNET_ENVIRONMENT"] = "Production",
                ["ConnectionStrings__PostgreSql"] = configuration.GetConnectionString("PostgreSql"),
                ["ConnectionStrings__Redis"] = configuration.GetConnectionString("Redis"),
                ["Logging__LogLevel__Default"] = "Warning",
            },
        };
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Worker failed to start.");
        try
        {
            await scenario();
            Assert.That(process.HasExited, Is.False);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill();
            }
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
    }
}
