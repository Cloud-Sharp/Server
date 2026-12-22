using System.Text.Json;
using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.TrashOperations;
using CloudSharp.Core.Domain.TrashOperations.Event;
using CloudSharp.Core.Messaging;
using CloudSharp.Infrastructure.Messaging.RedisStreams;
using CloudSharp.Infrastructure.Persistence.Entities;
using FluentResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NUnit.Framework;

namespace CloudSharp.Worker.IntegrationTests;

public sealed partial class ConsumerGroupTests
{
    [Test]
    public async Task Worker_ShouldTrashATreeOnlyAfterTheEarlierOperationInsideItFinishes()
    {
        using var host = CreateWorkerHost();
        var operations = await SeedTreeAsync(host,
        [
            new(1, null, "FOLDER", "TRASHING", 2), new(2, 1, "FOLDER", "TRASHING", 1), new(3, 2, "FILE"),
            new(4, 2, "FOLDER"), new(5, 4, "FILE"), new(6, 1, "FILE"),
        ], (TrashOperationType.Trash, 2, TrashOperationStatus.Pending), (TrashOperationType.Trash, 1, TrashOperationStatus.Pending));
        var (inner, outer) = (operations[0], operations[1]);
        // 바깥 작업의 메시지를 먼저 받아도 안쪽 작업이 끝날 때까지 기다린다.
        var now = DateTimeOffset.UtcNow;
        await PublishAsync(host, new TrashOperationRequested(outer, now.AddSeconds(-2)), new TrashOperationRequested(inner, now.AddSeconds(-1)));

        await RunUntilSettledAsync(host);

        var entries = await EntriesAsync(host);
        Assert.That(entries.Select(entry => entry.Status), Is.All.EqualTo(ContentLifecycleStatus.Trashed));
        Assert.That(entries.ToDictionary(entry => entry.Id, entry => entry.TrashOperationId), Is.EqualTo(
            new Dictionary<long, long?> { [1] = 2, [2] = 1, [3] = 1, [4] = 1, [5] = 1, [6] = 2 }));
        var rows = await QueryAsync(host, db => db.TrashOperations.AsNoTracking().OrderBy(row => row.Id).ToListAsync());
        Assert.That(rows.Select(row => (row.Status, row.Attempt, row.ProcessedCount)), Is.EqualTo(
            new[] { (TrashOperationStatus.Completed, 1, 4L), (TrashOperationStatus.Completed, 1, 2L) }));
        Assert.That(await EventsAsync(host, "TreeTrashed"), Is.EqualTo(new[] { inner, outer }));
        Assert.That(await EventsAsync(host, "TrashOperationRequested"), Is.EqualTo(new[] { outer, inner, outer }));
        Assert.That(await QueryAsync(host, db => db.WorkerJobExecutions.OrderBy(job => job.Id).Select(job => job.ResultJson).ToListAsync()),
            Is.EqualTo(new[] { "{\"status\": \"PENDING\"}", "{\"status\": \"COMPLETED\"}", "{\"status\": \"COMPLETED\"}" }));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Worker_ShouldNotWakeAQuarantinedAncestorWhenAChildFinishes(bool published)
    {
        using var host = CreateWorkerHost();
        var operations = await SeedTreeAsync(host,
        [
            new(1, null, "FOLDER", "TRASHING", 2), new(2, 1, "FOLDER", "TRASHING", 1),
            new(3, 2, "FILE"), new(4, 1, "FILE"),
        ], (TrashOperationType.Trash, 2, TrashOperationStatus.Pending), (TrashOperationType.Trash, 1, TrashOperationStatus.Pending));
        var (inner, outer) = (operations[0], operations[1]);
        var request = new TrashOperationRequested(outer, DateTimeOffset.UtcNow.AddSeconds(-1));
        await PublishAsync(host, request);
        var eventId = await QueryAsync(host, db => db.OutboxEvents.Select(e => e.EventId).SingleAsync());
        await QueryAsync(host, db => db.Database.ExecuteSqlAsync(
            $"UPDATE outbox_events SET event_version = 2 WHERE event_id = {eventId}"));
        await using var scope = host.Services.CreateAsyncScope();
        var relay = scope.ServiceProvider.GetRequiredService<IOutboxRelay>();
        if (published)
        {
            // 새 버전의 발행자가 이미 전달한 경우에는 소비자가 격리한다. 미발행이면 Relay가 격리한다.
            var message = EventCatalog.Map(request)!.Message with { EventId = eventId, EventVersion = 2 };
            var streamId = await Redis.StreamAddAsync(Stream, EventStreamCodec.Field,
                JsonSerializer.Serialize(message, JsonSerializerOptions.Web));
            await QueryAsync(host, db => db.Database.ExecuteSqlAsync($"""
                UPDATE outbox_events SET status = 'PUBLISHED', published_at = now(), stream_message_id = {streamId.ToString()}
                WHERE event_id = {eventId}
                """));
            await Runner(host).ConsumeAsync(default);
            Assert.That((await JobAsync(host, eventId))!.Status, Is.EqualTo(WorkerExecutionStatus.Dead));
        }
        else
        {
            await relay.PublishBatchAsync(default);
            Assert.That(await QueryAsync(host, db => db.OutboxEvents.Select(e => e.Status).SingleAsync()),
                Is.EqualTo(OutboxStatus.Dead));
        }

        await PublishAsync(host, new TrashOperationRequested(inner, DateTimeOffset.UtcNow));
        await relay.PublishBatchAsync(default);
        await Runner(host).ConsumeAsync(default);

        var completed = await QueryAsync(host, db => db.TrashOperations.SingleAsync(row => row.PublicId == inner));
        Assert.That(completed.Status, Is.EqualTo(TrashOperationStatus.Completed));
        var original = await QueryAsync(host, db => db.OutboxEvents.SingleAsync(e => e.EventId == eventId));
        Assert.That(original.Status, Is.EqualTo(published ? OutboxStatus.Published : OutboxStatus.Dead));
        Assert.That(await Redis.StreamLengthAsync(Dlq), Is.EqualTo(published ? 1 : 0));
        Assert.That(await EventsAsync(host, "TrashOperationRequested"), Is.EqualTo(new[] { outer, inner }));
        var waiting = await QueryAsync(host, db => db.TrashOperations.SingleAsync(row => row.PublicId == outer));
        Assert.That((waiting.Status, waiting.Attempt), Is.EqualTo((TrashOperationStatus.Pending, 0)));
    }

    [Test]
    public async Task Worker_ShouldRestoreOnlyWhatTheRootOperationTrashed()
    {
        using var host = CreateWorkerHost();
        var operations = await SeedTreeAsync(host,
        [
            new(1, null, "FOLDER", "RESTORING", 2), new(2, 1, "FOLDER", "TRASHED", 2), new(3, 2, "FILE", "TRASHED", 2),
            new(4, 1, "FOLDER", "TRASHED", 1), new(5, 4, "FILE", "TRASHED", 1),
        ], (TrashOperationType.Trash, 4, TrashOperationStatus.Completed), (TrashOperationType.Trash, 1, TrashOperationStatus.Completed),
            (TrashOperationType.Restore, 1, TrashOperationStatus.Pending));
        await PublishAsync(host, new TrashOperationRequested(operations[2], DateTimeOffset.UtcNow));

        await RunUntilSettledAsync(host);

        var entries = await EntriesAsync(host);
        Assert.That(entries.Take(3).Select(entry => (entry.Status, entry.TrashOperationId, entry.TrashedAt)),
            Is.All.EqualTo((ContentLifecycleStatus.Active, null as long?, null as DateTimeOffset?)));
        Assert.That(entries.Skip(3).Select(entry => (entry.Status, entry.TrashOperationId)),
            Is.All.EqualTo((ContentLifecycleStatus.Trashed, (long?)1)));
        Assert.That(await EventsAsync(host, "TreeRestored"), Is.EqualTo(new[] { operations[2] }));
    }

    [Test]
    public async Task Worker_ShouldRetryAFailedPurgeAndReleaseUsageOnce()
    {
        var failures = 0;
        var storage = new StorageDeleter
        {
            Delete = file => Task.FromResult(file.StorageObjectKey == "objects/5" && Interlocked.Increment(ref failures) == 1
                ? Result.Fail("storage is read-only") : Result.Ok()),
        };
        using var host = CreateWorkerHost(storage: storage, settings:
        [
            ("Workers:TrashRecovery:Interval", "00:00:00.200"), ("Workers:TrashRecovery:InitialBackoff", "00:00:00"),
            ("Workers:TrashRecovery:Jitter", "00:00:00"),
        ]);
        var operations = await SeedTreeAsync(host,
        [
            new(1, null, "FOLDER", "PURGING", 3), new(2, 1, "FILE", "TRASHED", 2), new(3, 1, "FOLDER", "TRASHED", 2),
            new(4, 3, "FILE", "TRASHED", 2), new(5, 3, "FILE", "TRASHED", 1), new(6, null, "FILE"),
        ], (TrashOperationType.Trash, 5, TrashOperationStatus.Completed), (TrashOperationType.Trash, 1, TrashOperationStatus.Completed),
            (TrashOperationType.Purge, 1, TrashOperationStatus.Pending));
        await PublishAsync(host, new TrashOperationRequested(operations[2], DateTimeOffset.UtcNow));

        await host.StartAsync();
        try
        {
            await UntilAsync(async () => await QueryAsync(host, db => db.TrashOperations.AnyAsync(
                row => row.Id == 3 && row.Status == TrashOperationStatus.Completed)));
            await UntilAsync(() => SettledAsync(host));
        }
        finally { await host.StopAsync(); }

        var entries = await EntriesAsync(host);
        Assert.That(entries.Take(5).Select(entry => entry.Status), Is.All.EqualTo(ContentLifecycleStatus.Purged));
        Assert.That(entries[5].Status, Is.EqualTo(ContentLifecycleStatus.Active));
        Assert.That(await UsedBytesAsync(host), Is.EqualTo(10), "Only the file outside the purged tree still counts.");
        Assert.That(storage.Calls.Distinct(), Is.EquivalentTo(new[] { "objects/2", "objects/4", "objects/5" }));
        var operation = await QueryAsync(host, db => db.TrashOperations.AsNoTracking().SingleAsync(row => row.Id == 3));
        Assert.That((operation.Attempt, operation.LastErrorCode, operation.ProcessedCount), Is.EqualTo((2, null as string, 5L)));
        Assert.That(await EventsAsync(host, "TrashOperationFailed"), Is.EqualTo(new[] { operations[2] }));
        Assert.That(await EventsAsync(host, "TreePurged"), Is.EqualTo(new[] { operations[2] }));
        // 업무 실패를 저장한 Job은 성공이다. 격리하면 TR-08의 재시도까지 막힌다.
        Assert.That(await QueryAsync(host, db => db.WorkerJobExecutions.Select(job => job.Status).Distinct().ToListAsync()),
            Is.EqualTo(new[] { WorkerExecutionStatus.Succeeded }));
        Assert.That(await Redis.StreamLengthAsync(Dlq), Is.Zero);
    }

    [Test]
    public async Task ConsumeAsync_ShouldRejectTheEarlierAttemptAfterTakeover()
    {
        (string, string)[] longLease =
        [
            ("Workers:ConsumerGroups:trash:LeaseDuration", "00:00:20"), ("Workers:ConsumerGroups:trash:ClaimIdle", "00:00:21"),
        ];
        var stuck = new Gate();
        using var first = CreateWorkerHost(settings: longLease, storage: new StorageDeleter
        {
            Delete = async _ =>
            {
                await stuck.PassAsync(CancellationToken.None);
                return Result.Ok();
            },
        });
        string? secondOwner = null;
        IHost? takeover = null;
        using var second = takeover = CreateWorkerHost(settings: longLease, storage: new StorageDeleter
        {
            Delete = async _ =>
            {
                secondOwner = await OwnerAsync(takeover!);
                return Result.Ok();
            },
        });
        var operation = (await SeedTreeAsync(first, [new(1, null, "FILE", "PURGING", 1), new(2, null, "FILE")],
            (TrashOperationType.Purge, 1, TrashOperationStatus.Pending))).Single();
        var message = EventCatalog.Map(new TrashOperationRequested(operation, DateTimeOffset.UtcNow))!.Message;
        var streamId = await SendAsync(message);
        var earlier = Runner(first).ConsumeAsync(default);
        try
        {
            await stuck.Started.WaitAsync(Timeout);
            var job = (await JobAsync(first, message.EventId))!;
            Assert.That(await OwnerAsync(first), Is.EqualTo($"{job.JobId:N}:1"));
            // 저장소 I/O에 묶인 동안 실행 이력과 도메인의 점유가 모두 만료되고, 메시지는 인계할 수 있게 된다.
            await QueryAsync(first, db => db.Database.ExecuteSqlRawAsync("""
                UPDATE worker_job_executions SET lease_expires_at = clock_timestamp() WHERE status = 'PROCESSING';
                UPDATE trash_operations SET lease_expires_at = clock_timestamp() WHERE status = 'PROCESSING';
                """));
            await Redis.ExecuteAsync("XCLAIM", Stream, Consumers.Trash, "expired", 0, streamId, "IDLE", 60_000, "FORCE", "JUSTID");

            await Runner(second).ConsumeAsync(default);
            Assert.That(secondOwner, Is.EqualTo($"{job.JobId:N}:2"));
            Assert.That(await UsedBytesAsync(first), Is.EqualTo(10));
        }
        finally { stuck.Release(); }
        await earlier.WaitAsync(Timeout);

        var stored = await QueryAsync(first, db => db.TrashOperations.AsNoTracking().SingleAsync());
        Assert.That((stored.Status, stored.Attempt, stored.ProcessedCount), Is.EqualTo((TrashOperationStatus.Completed, 2, 1L)));
        Assert.That(await UsedBytesAsync(first), Is.EqualTo(10), "The earlier attempt must not release the usage again.");
        Assert.That((await EntriesAsync(first))[0].Version, Is.EqualTo(2));
        var final = (await JobAsync(first, message.EventId))!;
        Assert.That((final.Status, final.Attempt), Is.EqualTo((WorkerExecutionStatus.Succeeded, 2)));
        Assert.That(await EventsAsync(first, "TreePurged"), Has.Count.EqualTo(1));
        Assert.That(await PendingAsync(), Is.Zero);
    }

    private sealed record Node(long Id, long? Parent, string Type, string Status = "ACTIVE", long? Operation = null);

    /// <summary>파일마다 10바이트인 트리와 작업을 저장한다. 작업의 id는 1부터 순서대로이고 PublicId를 같은 순서로 돌려준다.</summary>
    private static Task<Guid[]> SeedTreeAsync(
        IHost host, Node[] nodes, params (TrashOperationType Type, long Root, TrashOperationStatus Status)[] operations) =>
        QueryAsync(host, async db =>
        {
            var now = DateTimeOffset.UtcNow.AddMinutes(-1);
            var used = nodes.Count(node => node.Type == "FILE") * 10L;
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO users (id, public_id, email, normalized_email, password_hash, created_at, updated_at)
                    VALUES (1, {Guid.CreateVersion7()}, 'worker@example.test', 'worker@example.test', 'unused', {now}, {now});
                INSERT INTO spaces (id, public_id, owner_user_id, name, storage_used_bytes, created_at, updated_at)
                    VALUES (1, {Guid.CreateVersion7()}, 1, 'Test', {used}, {now}, {now});
                INSERT INTO mounts (id, public_id, space_id, name, visibility, created_at, updated_at)
                    VALUES (1, {Guid.CreateVersion7()}, 1, 'Test', 'PRIVATE', {now}, {now});
                """);
            foreach (var node in nodes)
            {
                DateTimeOffset? trashedAt = node.Status is "TRASHED" or "RESTORING" or "PURGING" ? now : null;
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO directory_entries (id, public_id, space_id, mount_id, parent_folder_id, entry_type, name,
                        normalized_name, lifecycle_status, created_by_user_id, version, created_at, updated_at, trashed_at)
                        VALUES ({node.Id}, {Guid.CreateVersion7()}, 1, 1, {node.Parent}, {node.Type}::directory_entry_type_t,
                            {$"entry-{node.Id}"}, {$"ENTRY-{node.Id}"}, {node.Status}::content_lifecycle_status_t, 1, 1,
                            {now}, {now}, {trashedAt});
                    INSERT INTO folders (id, mount_id) SELECT {node.Id}, 1 WHERE {node.Type} = 'FOLDER';
                    INSERT INTO files (id, mount_id, storage_provider, storage_object_key, size_bytes, scan_status)
                        SELECT {node.Id}, 1, 'local', {$"objects/{node.Id}"}, 10, 'SKIPPED' WHERE {node.Type} = 'FILE';
                    """);
            }

            var ids = operations.Select(_ => Guid.CreateVersion7()).ToArray();
            foreach (var (operation, index) in operations.Select((operation, index) => (operation, index)))
            {
                DateTimeOffset? finishedAt = operation.Status == TrashOperationStatus.Completed ? now : null;
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO trash_operations (id, public_id, space_id, mount_id, requested_by_user_id, operation_type,
                        target_type, file_id, folder_id, status, created_at, updated_at, started_at, completed_at)
                        SELECT {index + 1L}, {ids[index]}, 1, 1, 1, {operation.Type.ToString().ToUpperInvariant()}::trash_operation_type_t,
                            entry_type::text::target_type_t, CASE WHEN entry_type = 'FILE' THEN id END,
                            CASE WHEN entry_type = 'FOLDER' THEN id END,
                            {operation.Status.ToString().ToUpperInvariant()}::trash_operation_status_t, {now}, {now}, {finishedAt}, {finishedAt}
                        FROM directory_entries WHERE id = {operation.Root}
                    """);
            }

            foreach (var node in nodes.Where(node => node.Operation.HasValue))
                await db.Database.ExecuteSqlAsync(
                    $"UPDATE directory_entries SET trash_operation_id = {node.Operation} WHERE id = {node.Id}");
            return ids;
        });

    private static Task<List<DirectoryEntryEntity>> EntriesAsync(IHost host) =>
        QueryAsync(host, db => db.DirectoryEntries.AsNoTracking().OrderBy(entry => entry.Id).ToListAsync());

    private static Task<long> UsedBytesAsync(IHost host) =>
        QueryAsync(host, db => db.Spaces.Select(space => space.UsedBytes).SingleAsync());

    private static Task<string?> OwnerAsync(IHost host) =>
        QueryAsync(host, db => db.TrashOperations.Select(row => row.WorkerId).SingleAsync());

    private static Task<List<Guid?>> EventsAsync(IHost host, string type) =>
        QueryAsync(host, db => db.OutboxEvents.Where(row => row.EventType == type).OrderBy(row => row.Id)
            .Select(row => row.AggregatePublicId).ToListAsync());
}
