using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence.Workers;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.Domain.TrashOperations;
using CloudSharp.Core.Messaging;
using CloudSharp.Core.UseCases;
using CloudSharp.Core.UseCases.FileAnalyses.Dtos;
using CloudSharp.Core.UseCases.FileAnalyses.Recoveries;
using CloudSharp.Core.UseCases.Trash.Dtos;
using CloudSharp.Core.UseCases.Trash.Recoveries;
using CloudSharp.Core.UseCases.Workers;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NUnit.Framework;

namespace CloudSharp.Worker.IntegrationTests;

public sealed partial class ConsumerGroupTests
{
    [Test]
    public async Task ReadLatestAsync_ShouldJoinOnlyNewestEventAndKeepMissingExecutionUntilLateSuccess()
    {
        using var host = CreateHost();
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var reader = scope.ServiceProvider.GetRequiredService<IJobDeliveryStatusReader>();
        var analysis = Guid.CreateVersion7();
        var latest = Guid.CreateVersion7();
        var now = DateTimeOffset.UtcNow.AddMinutes(-10);
        const string type = "FileAnalysisPlanned";
        Assert.That((await reader.ReadLatestAsync(type, analysis)).Value, Is.Null);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO outbox_events (event_id, event_type, aggregate_public_id, payload_json,
                occurred_at, created_at, available_at, status, published_at, stream_message_id)
            VALUES ({Guid.CreateVersion7()}, {type}, {analysis}, jsonb_build_object('analysisType', 'METADATA'),
                {now}, {now}, {now}, 'PENDING', NULL, NULL),
                ({latest}, {type}, {analysis}, jsonb_build_object('analysisType', 'MALWARE_SCAN'),
                {now}, {now}, {now}, 'PUBLISHED', {now}, '1-0'),
                ({Guid.CreateVersion7()}, {type}, {analysis}, jsonb_build_object('analysisType', 'THUMBNAIL'),
                {now.AddMinutes(-1)}, {now}, {now}, 'PENDING', NULL, NULL)
            """);

        var snapshot = (await reader.ReadLatestAsync(type, analysis)).Value!;
        Assert.That(snapshot.EventId, Is.EqualTo(latest));
        Assert.That(snapshot.Executions, Is.Empty);
        Assert.That(JobDeliveryPolicy.Evaluate(snapshot, TimeSpan.FromMinutes(1)), Is.EqualTo(JobDeliveryState.Suspected));
        foreach (var group in new[] { Consumers.Metadata, Consumers.MalwareScan })
        {
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO worker_job_executions(job_id, source_event_id, consumer_group, source_stream_id, job_type,
                    status, consumer_name, started_at, heartbeat_at, completed_at)
                VALUES ({Guid.CreateVersion7()}, {latest}, {group}, '1-0', {type},
                    'SUCCEEDED', 'late', now(), now(), now())
                """);
            snapshot = (await reader.ReadLatestAsync(type, analysis)).Value!;
            Assert.That(JobDeliveryPolicy.Evaluate(snapshot, TimeSpan.FromMinutes(1)),
                Is.EqualTo(group == Consumers.Metadata ? JobDeliveryState.Suspected : JobDeliveryState.Succeeded));
        }
        Assert.That(snapshot.Executions, Has.Count.EqualTo(2));
        Assert.That(await db.OutboxEvents.CountAsync(), Is.EqualTo(3));
    }

    [Test]
    public async Task RecoverAsync_ShouldSerializeCompetingRecoveryAndReplanInsideFileLock()
    {
        using var host = CreateHost();
        var file = Guid.CreateVersion7();
        var operation = Guid.CreateVersion7();
        await SeedAsync(host, file, operation);
        await Task.WhenAll(RecoverTrashAsync(host), RecoverTrashAsync(host));
        var plans = await Task.WhenAll(RecoverAnalysesAsync(host), RecoverAnalysesAsync(host));
        Assert.That(plans.Sum(x => x.ReplannedFileCount), Is.EqualTo(1));

        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var events = await db.OutboxEvents.AsNoTracking().ToListAsync();
        Assert.That(events.Select(x => x.EventType),
            Is.EquivalentTo(new[] { "TrashOperationRequested", "FileAnalysisPlanned" }));
        Assert.That(events.Single(x => x.EventType == "TrashOperationRequested").AggregatePublicId, Is.EqualTo(operation));
        Assert.That((await db.FileAnalyses.SingleAsync()).AnalysisType, Is.EqualTo(FileAnalysisType.Metadata));
    }

    [Test]
    public async Task RecoverAsync_ShouldPreserveSuspectedAndQuarantinedJobsAndRedeliverOnlyEligibleAnalysis()
    {
        var alerts = new Alerts();
        using var host = CreateHost(customize: services => services.AddSingleton<IJobDeliveryAlerts>(alerts));
        var operation = Guid.CreateVersion7();
        await SeedAsync(host, Guid.CreateVersion7(), operation);
        var pending = Guid.CreateVersion7();
        var timedOut = Guid.CreateVersion7();
        var expiredEvent = Guid.CreateVersion7();
        var suspected = Guid.CreateVersion7();
        var now = DateTimeOffset.UtcNow.AddMinutes(-15);
        await using (var seed = host.Services.CreateAsyncScope())
        {
            var database = seed.ServiceProvider.GetRequiredService<AppDbContext>();
            await database.Database.ExecuteSqlAsync($"""
                INSERT INTO file_analyses(public_id, file_id, mount_id, analysis_type, status, schema_version,
                    execution_sequence, attempt, created_at, started_at, job_id)
                VALUES ({pending}, 1, 1, 'METADATA', 'PENDING', 1, 1, 0, {now}, NULL, NULL),
                    ({timedOut}, 1, 1, 'MALWARE_SCAN', 'PROCESSING', 1, 1, 1, {now}, {now}, {Guid.CreateVersion7()});
                INSERT INTO outbox_events(event_id, event_type, aggregate_public_id, payload_json,
                    occurred_at, created_at, available_at, status, published_at, stream_message_id)
                VALUES ({expiredEvent}, 'FileAnalysisPlanned', {timedOut}, jsonb_build_object('analysisType','MALWARE_SCAN'),
                    {now}, {now}, {now}, 'PUBLISHED', {now}, '3-0'),
                    ({suspected}, 'TrashOperationRequested', {operation}, jsonb_build_object(),
                    {now}, {now}, {now}, 'PUBLISHED', {now}, '4-0');
                INSERT INTO worker_job_executions(job_id, source_event_id, consumer_group, source_stream_id, job_type,
                    status, consumer_name, started_at, heartbeat_at, completed_at, failure_id, last_error_code)
                VALUES ({Guid.CreateVersion7()}, {expiredEvent}, 'malware-scan', '3-0', 'FileAnalysisPlanned',
                    'FAILED', 'failed', now(), now(), now(), {Guid.CreateVersion7()}, 'JOB_PROCESSING_FAILED')
                """);
        }
        await RecoverTrashAsync(host);
        var results = await Task.WhenAll(RecoverAnalysesAsync(host), RecoverAnalysesAsync(host));
        Assert.That(results.Sum(x => x.RedeliveredCount), Is.EqualTo(1));
        Assert.That(results.Sum(x => x.TimedOutCount + x.ReplannedFileCount), Is.Zero);
        Assert.That(alerts.Items, Is.EqualTo(new[] { (suspected, Consumers.Trash) }));

        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.That(await db.OutboxEvents.CountAsync(), Is.EqualTo(3));
        Assert.That((await db.OutboxEvents.SingleAsync(x => x.EventId == suspected)).Status,
            Is.EqualTo(OutboxStatus.Published));
        Assert.That((await db.OutboxEvents.SingleAsync(x => x.Status == OutboxStatus.Pending)).AggregatePublicId,
            Is.EqualTo(pending));
        Assert.That((await db.FileAnalyses.SingleAsync(x => x.PublicId == timedOut)).Status,
            Is.EqualTo(FileAnalysisStatus.Processing));
        Assert.That(await Redis.StreamLengthAsync(Stream), Is.Zero);
        Assert.That(await Redis.StreamLengthAsync(Dlq), Is.Zero);
    }

    [Test]
    public async Task RecoverAsync_ShouldRetryFailedTrashAndScheduleTimedOutAnalysisOnce()
    {
        using var host = CreateHost();
        var operation = Guid.CreateVersion7();
        var analysis = Guid.CreateVersion7();
        var old = DateTimeOffset.UtcNow.AddMinutes(-15);
        await SeedAsync(host, Guid.CreateVersion7(), operation);
        await using (var seed = host.Services.CreateAsyncScope())
        {
            var db = seed.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Database.ExecuteSqlAsync($"""
                UPDATE trash_operations SET status = 'FAILED', attempt = 1, started_at = {old.AddMinutes(-1)},
                    completed_at = {old}, updated_at = {old}, last_error_code = {ErrorCodes.Trash.StorageDeleteFailed}
                WHERE public_id = {operation};
                INSERT INTO file_analyses(public_id, file_id, mount_id, analysis_type, status, schema_version,
                    execution_sequence, attempt, created_at, started_at, job_id)
                VALUES ({analysis}, 1, 1, 'METADATA', 'PROCESSING', 1, 1, 1, {old}, {old}, {Guid.CreateVersion7()})
                """);
        }

        await RecoverTrashAsync(host);
        var first = await RecoverAnalysesAsync(host);
        await RecoverTrashAsync(host);
        var second = await RecoverAnalysesAsync(host);
        Assert.That(first.TimedOutCount, Is.EqualTo(1));
        Assert.That(second.TimedOutCount + second.RedeliveredCount + second.ReplannedFileCount, Is.Zero);

        await using var scope = host.Services.CreateAsyncScope();
        var observed = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var trash = await observed.TrashOperations.AsNoTracking().SingleAsync();
        Assert.That(trash.Status, Is.EqualTo(TrashOperationStatus.Pending));
        Assert.That(trash.Attempt, Is.EqualTo(1));
        var analyses = await observed.FileAnalyses.AsNoTracking().OrderBy(x => x.ExecutionSequence).ToListAsync();
        Assert.That(analyses, Has.Count.EqualTo(2));
        Assert.That(analyses[0].ErrorCode, Is.EqualTo(ErrorCodes.FileAnalysis.Timeout));
        Assert.That(analyses[1].Status, Is.EqualTo(FileAnalysisStatus.Pending));
        Assert.That(analyses[1].Attempt, Is.EqualTo(1));
        var events = await observed.OutboxEvents.AsNoTracking().ToListAsync();
        Assert.That(events.Select(x => x.EventType), Is.EquivalentTo(new[]
            { "TrashOperationRequested", "FileAnalysisFailed", "FileAnalysisPlanned" }));
        var plan = events.Single(x => x.EventType == "FileAnalysisPlanned");
        Assert.That(plan.AggregatePublicId, Is.EqualTo(analyses[1].PublicId));
        Assert.That(plan.AvailableAt, Is.GreaterThan(plan.OccurredAt));
    }

    private static async Task SeedAsync(IHost host, Guid file, Guid operation)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var old = DateTimeOffset.UtcNow.AddHours(-1);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO users (id, public_id, email, normalized_email, password_hash, created_at, updated_at)
                VALUES (1, {Guid.CreateVersion7()}, 'worker@example.test', 'worker@example.test', 'unused', {old}, {old});
            INSERT INTO spaces (id, public_id, owner_user_id, name, created_at, updated_at)
                VALUES (1, {Guid.CreateVersion7()}, 1, 'Test', {old}, {old});
            INSERT INTO mounts (id, public_id, space_id, name, visibility, created_at, updated_at)
                VALUES (1, {Guid.CreateVersion7()}, 1, 'Test', 'PRIVATE', {old}, {old});
            INSERT INTO directory_entries (id, public_id, space_id, mount_id, entry_type, name, normalized_name,
                lifecycle_status, created_by_user_id, version, created_at, updated_at)
                VALUES (1, {file}, 1, 1, 'FILE', 'a.png', 'a.png', 'ACTIVE', 1, 1, {old}, {old});
            INSERT INTO files (id, mount_id, storage_provider, storage_object_key, size_bytes, scan_status)
                VALUES (1, 1, 'local', 'test/a.png', 10, 'SKIPPED');
            INSERT INTO trash_operations (public_id, space_id, mount_id, requested_by_user_id, operation_type,
                target_type, file_id, status, created_at, updated_at)
                VALUES ({operation}, 1, 1, 1, 'TRASH', 'FILE', 1, 'PENDING', {old}, {old})
            """);
    }

    private static async Task RecoverTrashAsync(IHost host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var useCase = scope.ServiceProvider.GetRequiredService<IUseCase<RecoverTrashOperationsCommand, RecoverTrashOperationsResultDto>>();
        var result = await useCase.ExecuteAsync(new());
        Assert.That(result.IsSuccess, Is.True, result.ToString());
    }

    private static async Task<RecoverFileAnalysesResultDto> RecoverAnalysesAsync(IHost host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var useCase = scope.ServiceProvider.GetRequiredService<IUseCase<RecoverFileAnalysesCommand, RecoverFileAnalysesResultDto>>();
        return (await useCase.ExecuteAsync(new())).Value;
    }

    private sealed class Alerts : IJobDeliveryAlerts
    {
        public List<(Guid, string)> Items { get; } = [];
        public void Suspected(Guid eventId, string consumerGroup, TimeSpan elapsed) => Items.Add((eventId, consumerGroup));
    }
}
