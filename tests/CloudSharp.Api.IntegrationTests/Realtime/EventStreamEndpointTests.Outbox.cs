using System.Data.Common;
using CloudSharp.Api.IntegrationTests.Spaces;
using CloudSharp.Api.IntegrationTests.TestHost;
using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Messaging;
using CloudSharp.Core.Abstractions.Persistence.Memberships;
using CloudSharp.Core.Abstractions.Persistence.Tags;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Domain.Common.Event;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.Domain.FileAnalyses.Event;
using CloudSharp.Core.Domain.Memberships;
using CloudSharp.Core.Domain.Memberships.Event;
using CloudSharp.Core.Domain.Tags;
using CloudSharp.Infrastructure.Messaging.RedisStreams;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Entities;
using FluentResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace CloudSharp.Api.IntegrationTests.Realtime;

public sealed partial class EventStreamEndpointTests
{
    [Test]
    public async Task SuspendMember_ShouldPublishAfterCommitAndDeduplicateDeliveryAfterLeaseRecovery()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = timeout.Token;
        var session = await RegisterAsync(TestData.NewRegistration());
        var target = new SpaceTestUser(session.User.UserPublicId, await GetUserIdAsync(session.User.UserPublicId),
            session.AccessToken);
        var owner = await RegisterSpaceUserAsync();
        var space = await SeedSpaceAsync(owner);
        var membership = await SeedMembershipAsync(space, target, owner);
        using var response = await OpenAsync(session, null, ct);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(ct));

        var path = MembershipIntegrationTestBase.MembershipPath(space.PublicId, membership.PublicId);
        using var result = await SendSpaceActionAsync(HttpMethod.Post, $"{path}/suspend", owner, "\"v1\"");
        await MembershipIntegrationTestBase.ReadMembershipAsync(result);
        await using var scope = Environment.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var redis = Environment.TestRedis.GetDatabase();
        var row = await db.OutboxEvents.AsNoTracking().SingleAsync(ct);
        Assert.That(row.Status, Is.EqualTo(OutboxStatus.Pending));
        Assert.That(row.EventType, Is.EqualTo(nameof(SpaceMemberSuspended)));
        Assert.That(row.AggregatePublicId, Is.EqualTo(membership.PublicId));
        Assert.That(row.PayloadJson, Does.Contain(space.PublicId.ToString()).And.Contain(target.PublicId.ToString()));
        Assert.That(row.PayloadJson, Does.Not.Contain("userId").And.Not.Contain("spaceId"));
        Assert.That((await db.SpaceMemberships.SingleAsync(ct)).Status, Is.EqualTo(SpaceMembershipStatus.Suspended));
        Assert.That(await redis.StreamLengthAsync(EventStreamCodec.Stream), Is.Zero);

        var claimed = await Task.WhenAll(PublishAsync(ct), PublishAsync(ct));
        Assert.That(claimed, Is.EquivalentTo(new[] { 0, 1 }));
        var signal = await ReadEventAsync(reader, ct);
        Assert.That(signal, Does.Contain("event: space.access.changed").And.Contain(space.PublicId.ToString()));
        var consumer = scope.ServiceProvider.GetRequiredKeyedService<IConsumerGroupRunner>(Consumers.Notification);
        Assert.That(await consumer.ConsumeAsync(ct), Is.EqualTo(1));
        Assert.That(await ReadEventAsync(reader, ct), Does.Contain("event: notification.created"));

        // 첫 XADD는 성공했지만 발행 결과를 저장하기 전에 종료한 상태를 재현한다.
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE outbox_events SET status = 'PROCESSING', stream_message_id = NULL, published_at = NULL,
                locked_by = 'interrupted', locked_until = now() - interval '1 second'
            """, ct);
        Assert.That(await PublishAsync(ct), Is.EqualTo(1));
        Assert.That(await consumer.ConsumeAsync(ct), Is.EqualTo(1));
        var entries = await redis.StreamRangeAsync(EventStreamCodec.Stream);
        Assert.That(entries, Has.Length.EqualTo(2));
        Assert.That(entries[0][EventStreamCodec.Field].ToString(), Does.Contain(row.EventId.ToString()));
        Assert.That(entries[1][EventStreamCodec.Field], Is.EqualTo(entries[0][EventStreamCodec.Field]));
        var published = await db.OutboxEvents.AsNoTracking().SingleAsync(ct);
        Assert.That(published.Status, Is.EqualTo(OutboxStatus.Published));
        Assert.That(published.StreamMessageId, Is.EqualTo(entries[1].Id.ToString()));
        Assert.That(published.Attempts, Is.EqualTo(2));
        Assert.That((await db.Notifications.SingleAsync(ct)).RecipientUserId, Is.EqualTo(target.Id));
        Assert.That((await db.WorkerJobExecutions.SingleAsync(ct)).SourceEventId, Is.EqualTo(row.EventId));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task MultipleSaves_ShouldKeepSnapshotsAndOnlyClearCommittedEvents(bool rollback)
    {
        var owner = await RegisterSpaceUserAsync();
        var target = await RegisterSpaceUserAsync();
        var space = await SeedSpaceAsync(owner);
        var entity = await SeedMembershipAsync(space, target, owner);
        await using var scope = Environment.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var tx = scope.ServiceProvider.GetRequiredService<ITransactionExecutor>();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var repo = scope.ServiceProvider.GetRequiredService<ISpaceMembershipRepository>();
        var member = (await repo.FindByPublicIdAsync(space.Id, entity.PublicId)).Value!;
        Assert.That(member.DomainEvents, Is.Empty);

        var outcome = await tx.ExecuteAsync(async ct =>
        {
            Assert.That(member.Suspend(Clock.UtcNow, space.PublicId, target.PublicId).IsSuccess);
            Assert.That((await repo.UpdateAsync(member, 1, ct)).IsSuccess);
            Assert.That((await uow.SaveChangesAsync(ct)).IsSuccess);
            Assert.That((await uow.SaveChangesAsync(ct)).IsSuccess);
            Assert.That(member.DomainEvents, Has.Count.EqualTo(1));
            Assert.That(await db.OutboxEvents.CountAsync(ct), Is.EqualTo(1));
            Assert.That(member.Activate(Clock.UtcNow, space.PublicId, target.PublicId).IsSuccess);
            Assert.That((await repo.UpdateAsync(member, 2, ct)).IsSuccess);
            Assert.That((await uow.SaveChangesAsync(ct)).IsSuccess);
            Assert.That(await db.OutboxEvents.CountAsync(ct), Is.EqualTo(2));
            // 저장소에 다시 등록하지 않은 변경은 이번 커밋에 포함되지 않는다.
            Assert.That(member.Suspend(Clock.UtcNow, space.PublicId, target.PublicId).IsSuccess);
            return rollback ? Result.Fail("abort") : Result.Ok();
        });

        Assert.That(outcome.IsFailed, Is.EqualTo(rollback));
        Assert.That(member.DomainEvents, Has.Count.EqualTo(rollback ? 3 : 1));
        Assert.That((await db.SpaceMemberships.SingleAsync()).Version, Is.EqualTo(rollback ? 1 : 3));
        var rows = await db.OutboxEvents.OrderBy(e => e.Id).ToArrayAsync();
        if (rollback)
        {
            Assert.That(rows, Is.Empty);
            Assert.That(await PublishAsync(default), Is.Zero);
            Assert.That(await Environment.TestRedis.GetDatabase().StreamLengthAsync(EventStreamCodec.Stream), Is.Zero);
            Assert.That(await db.Notifications.CountAsync(), Is.Zero);
            return;
        }
        Assert.That(rows.Select(r => r.EventType), Is.EqualTo(new[] { "SpaceMemberSuspended", "SpaceMemberActivated" }));
        Assert.That(rows.Select(r => r.EventId), Is.Unique);
    }

    [Test]
    public async Task AutoTag_ShouldRollBackTagAndEventWhenTheFollowingStepFails()
    {
        var space = await SeedSpaceAsync(await RegisterSpaceUserAsync());
        await using var scope = Environment.Factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var tag = Tag.CreateForAutoTag(space.Id, "magika:image", "image", "#222222", Clock.UtcNow).Value;
        var result = await services.GetRequiredService<ITransactionExecutor>().ExecuteAsync(async ct =>
        {
            Assert.That((await services.GetRequiredService<ITagWriter>().AddAsync(tag, ct)).IsSuccess);
            Assert.That((await services.GetRequiredService<IUnitOfWork>().SaveChangesAsync(ct)).IsSuccess);
            var staged = await services.GetRequiredService<AppDbContext>().OutboxEvents.SingleAsync(ct);
            Assert.That(staged.EventType, Is.EqualTo("TagCreated"));
            Assert.That(staged.PayloadJson, Does.Contain(space.PublicId.ToString()));
            return Result.Fail("File link failed");
        });
        Assert.That(result.IsFailed);
        await using var verification = Environment.Factory.Services.CreateAsyncScope();
        var db = verification.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.That(await db.Tags.CountAsync(), Is.Zero);
        Assert.That(await db.OutboxEvents.CountAsync(), Is.Zero);
        Assert.That(tag.DomainEvents, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task DuplicateEventId_ShouldRollBackBusinessChangesAndKeepTheAggregateEvent()
    {
        var owner = await RegisterSpaceUserAsync();
        var target = await RegisterSpaceUserAsync();
        var space = await SeedSpaceAsync(owner);
        var entity = await SeedMembershipAsync(space, target, owner);
        await using var scope = Environment.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var tx = scope.ServiceProvider.GetRequiredService<ITransactionExecutor>();
        var repo = scope.ServiceProvider.GetRequiredService<ISpaceMembershipRepository>();
        var member = (await repo.FindByPublicIdAsync(space.Id, entity.PublicId)).Value!;
        Assert.That(member.Suspend(Clock.UtcNow, space.PublicId, target.PublicId).IsSuccess);
        await EnqueueAsync(member.DomainEvents.Single());
        var failed = await tx.ExecuteAsync(async ct =>
        {
            Assert.That((await repo.UpdateAsync(member, 1, ct)).IsSuccess);
            return await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(ct);
        });
        Assert.That(failed.IsFailed);
        Assert.That(member.DomainEvents, Has.Count.EqualTo(1));
        Assert.That((await db.SpaceMemberships.SingleAsync()).Status, Is.EqualTo(SpaceMembershipStatus.Active));
        Assert.That(await db.OutboxEvents.CountAsync(), Is.EqualTo(1));
    }

    [Test]
    public async Task Relay_ShouldRespectScheduleAndLiveLeaseAndQuarantineDamagedPayload()
    {
        var now = Clock.UtcNow;
        await EnqueueAsync(new FileAnalysisPlanned(Guid.CreateVersion7(), FileAnalysisType.Metadata, now.AddHours(1), now));
        Assert.That(await PublishAsync(default), Is.Zero);
        await using var scope = Environment.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE outbox_events SET status = 'PROCESSING', available_at = now(), locked_by = 'active',
                locked_until = now() + interval '1 minute'
            """);
        Assert.That(await PublishAsync(default), Is.Zero);
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE outbox_events SET locked_until = now() - interval '1 second', payload_json = jsonb_build_object()
            """);
        Assert.That(await PublishAsync(default), Is.EqualTo(1));
        var dead = await db.OutboxEvents.SingleAsync();
        Assert.That(dead.Status, Is.EqualTo(OutboxStatus.Dead));
        Assert.That(dead.LastErrorCode, Is.EqualTo("OUTBOX_INVALID_EVENT"));
        Assert.That(dead.LockedBy, Is.Null);
        Assert.That(await PublishAsync(default), Is.Zero);
        Assert.That(await Environment.TestRedis.GetDatabase().StreamLengthAsync(EventStreamCodec.Stream), Is.Zero);
    }

    [Test]
    public async Task Relay_ShouldBackOffAndPublishAfterRedisRecovers()
    {
        await using var scope = Environment.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await Environment.StopRedisAsync(save: true);
        try
        {
            await Environment.WaitForAppRedisConnectionAsync(false, TimeSpan.FromSeconds(20));
            await EnqueueAsync(new FileAnalysisPlanned(Guid.CreateVersion7(), FileAnalysisType.Metadata, Clock.UtcNow, Clock.UtcNow));
            Assert.That(await PublishAsync(default), Is.EqualTo(1));
            var pending = await db.OutboxEvents.AsNoTracking().SingleAsync();
            Assert.That(pending.Status, Is.EqualTo(OutboxStatus.Pending));
            Assert.That(pending.LastErrorCode, Is.EqualTo("REDIS_UNAVAILABLE"));
            Assert.That(pending.AvailableAt, Is.GreaterThan(pending.OccurredAt));
            Assert.That(pending.LockedUntil, Is.Null);
        }
        finally
        {
            await Environment.StartRedisAsync();
        }
        await db.Database.ExecuteSqlRawAsync("UPDATE outbox_events SET available_at = now()");
        Assert.That(await PublishAsync(default), Is.EqualTo(1));
        Assert.That((await db.OutboxEvents.SingleAsync()).Status, Is.EqualTo(OutboxStatus.Published));
    }

    [Test]
    public async Task Relay_ShouldNotOverwriteANewOwnerAfterXadd()
    {
        var now = Clock.UtcNow;
        await EnqueueAsync(new FileAnalysisPlanned(Guid.CreateVersion7(), FileAnalysisType.Metadata, now, now));
        await using var scope = Environment.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var hook = scope.ServiceProvider.GetRequiredService<LeaseHandoff>();
        hook.BeforeCompletion = async () =>
        {
            await using var other = Environment.Factory.Services.CreateAsyncScope();
            var successor = other.ServiceProvider.GetRequiredService<AppDbContext>();
            var rows = await successor.Database.ExecuteSqlRawAsync("""
                UPDATE outbox_events SET locked_by = 'successor', attempts = attempts + 1
                WHERE status = 'PROCESSING'
                """);
            Assert.That(rows, Is.EqualTo(1));
        };
        var relay = scope.ServiceProvider.GetRequiredService<IOutboxRelay>();
        Assert.That(await relay.PublishBatchAsync(default), Is.EqualTo(1));
        var current = await db.OutboxEvents.SingleAsync();
        Assert.That(current.Status, Is.EqualTo(OutboxStatus.Processing));
        Assert.That(current.LockedBy, Is.EqualTo("successor"));
        Assert.That(current.StreamMessageId, Is.Null);
        Assert.That(await Environment.TestRedis.GetDatabase().StreamLengthAsync(EventStreamCodec.Stream), Is.EqualTo(1));
    }

    private sealed class LeaseHandoff : DbCommandInterceptor
    {
        public Func<Task>? BeforeCompletion { get; set; }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (BeforeCompletion is { } handoff && command.CommandText.Contains("UPDATE outbox_events", StringComparison.Ordinal))
            {
                BeforeCompletion = null;
                await handoff();
            }
            return result;
        }
    }

    private async Task<int> PublishAsync(CancellationToken ct)
    {
        await using var scope = Environment.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IOutboxRelay>().PublishBatchAsync(ct);
    }

    private async Task EnqueueAsync(IDomainEvent source)
    {
        await using var scope = Environment.Factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var result = await services.GetRequiredService<ITransactionExecutor>().ExecuteAsync(async ct =>
        {
            services.GetRequiredService<IEventCollector>().Add(source);
            return await services.GetRequiredService<IUnitOfWork>().SaveChangesAsync(ct);
        });
        Assert.That(result.IsSuccess, Is.True, result.ToString());
    }
}
