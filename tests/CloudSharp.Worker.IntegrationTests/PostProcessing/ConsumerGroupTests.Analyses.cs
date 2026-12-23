using System.Collections.Concurrent;
using System.Text.Json;
using CloudSharp.Core.Abstractions.Observability;
using CloudSharp.Core.Abstractions.Persistence.FileAnalyses;
using CloudSharp.Core.Abstractions.Processing;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.Domain.FileAnalyses.Event;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.Domain.Files.Event;
using CloudSharp.Core.Domain.SystemSettings.Event;
using CloudSharp.Core.Domain.TrashOperations;
using CloudSharp.Core.Messaging;
using CloudSharp.Infrastructure.Messaging.RedisStreams;
using CloudSharp.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using NUnit.Framework;

namespace CloudSharp.Worker.IntegrationTests;

public sealed partial class ConsumerGroupTests
{
    [TestCase(true)]
    [TestCase(false)]
    public async Task Worker_ShouldScanAndExtractTheSameFileInParallel(bool scanFinishesFirst)
    {
        var scan = new Gate();
        var extraction = new Gate();
        var adapters = new AnalysisAdapters
        {
            Scan = async (_, ct) =>
            {
                await scan.PassAsync(ct);
                return new MalwareScanResult(MalwareScanVerdict.Passed);
            },
            Extract = async (_, ct) =>
            {
                await extraction.PassAsync(ct);
                return new MetadataExtractionResult("image", MimeType: "image/png");
            },
        };
        using var host = CreateWorkerHost(adapters);
        var created = (await SeedPendingFilesAsync(host, 1)).Single();
        await PublishAsync(host, created);
        var duplicate = EventCatalog.Map(created)!.Message;
        await SendAsync(duplicate);
        await SendAsync(duplicate);
        await host.StartAsync();
        try
        {
            // 어느 쪽도 끝내지 않았는데 둘 다 시작했다면 한 Worker에서 동시에 실행 중이다.
            await Task.WhenAll(scan.Started, extraction.Started).WaitAsync(Timeout);
            var scanPlan = await PlannedAsync(host, FileAnalysisType.MalwareScan);
            var metadataPlan = await PlannedAsync(host, FileAnalysisType.Metadata);
            Assert.That(scanPlan.EventId, Is.Not.EqualTo(metadataPlan.EventId));
            Assert.That(scanPlan.AggregatePublicId, Is.Not.EqualTo(metadataPlan.AggregatePublicId));
            Assert.That((await SingleJobAsync(host, scanPlan)).ConsumerGroup, Is.EqualTo(Consumers.MalwareScan));
            Assert.That((await SingleJobAsync(host, metadataPlan)).ConsumerGroup, Is.EqualTo(Consumers.Metadata));

            var (first, firstPlan, second, secondPlan) = scanFinishesFirst
                ? (scan, scanPlan, extraction, metadataPlan) : (extraction, metadataPlan, scan, scanPlan);
            first.Release();
            await UntilAsync(async () => (await SingleJobAsync(host, firstPlan)).Status == WorkerExecutionStatus.Succeeded
                && await PendingAsync(scanFinishesFirst ? Consumers.MalwareScan : Consumers.Metadata) == 0);
            Assert.That((await SingleJobAsync(host, secondPlan)).Status, Is.EqualTo(WorkerExecutionStatus.Processing));
            second.Release();
            await UntilAsync(() => SettledAsync(host));
        }
        finally
        {
            scan.Release();
            extraction.Release();
            await host.StopAsync();
        }

        await AssertAnalyzedAsync(host, created);
        Assert.That(adapters.Scans, Has.Count.EqualTo(1));
        Assert.That(adapters.Extractions, Has.Count.EqualTo(1));
        Assert.That(adapters.Thumbnails, Has.Count.EqualTo(1));
        Assert.That((await SingleJobAsync(host, await PlannedAsync(host, FileAnalysisType.Thumbnail))).ConsumerGroup,
            Is.EqualTo(Consumers.Metadata));
        Assert.That(await Redis.StreamLengthAsync(Dlq), Is.Zero);
    }

    [Test]
    public async Task Worker_ShouldKeepBothResultsWhenTheyAreAppliedAtTheSameMoment()
    {
        // 파일마다 두 실행기를 만나게 해 결과 반영을 겹친다. 그룹 이름이 모두 달라 매번 새 자동 Tag도 만든다.
        var arrivals = new ConcurrentDictionary<string, TaskCompletionSource>();
        async Task MeetAsync(string key, CancellationToken ct)
        {
            var mine = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var first = arrivals.GetOrAdd(key, mine);
            if (first == mine) await mine.Task.WaitAsync(ct);
            else first.SetResult();
        }

        using var host = CreateWorkerHost(new AnalysisAdapters
        {
            Scan = async (source, ct) =>
            {
                await MeetAsync(source.StorageObjectKey, ct);
                return new MalwareScanResult(MalwareScanVerdict.Passed);
            },
            Extract = async (source, ct) =>
            {
                await MeetAsync(source.StorageObjectKey, ct);
                return new MetadataExtractionResult(source.StorageObjectKey.Replace('/', '-'));
            },
        });
        var files = await SeedPendingFilesAsync(host, 20);
        await PublishAsync(host, files);

        await RunUntilSettledAsync(host);

        var rows = await QueryAsync(host, db => db.Files.AsNoTracking().ToListAsync());
        Assert.That(rows.Select(row => row.ScanStatus), Is.All.EqualTo(FileScanStatus.Passed));
        Assert.That(rows.Select(row => row.LatestMetadataAnalysisId), Is.All.Not.Null);
        Assert.That(await QueryAsync(host, db => db.FileTags.Select(link => link.FileId).Distinct().CountAsync()),
            Is.EqualTo(files.Length));
        // 교착이나 충돌 소진으로 보류·격리된 작업이 없어야 한다.
        var jobs = await QueryAsync(host, db => db.WorkerJobExecutions.AsNoTracking().ToListAsync());
        Assert.That(jobs, Has.Count.EqualTo(files.Length * 3));
        Assert.That(jobs.Select(job => (job.Status, job.Attempt)), Is.All.EqualTo((WorkerExecutionStatus.Succeeded, 1)));
    }

    [TestCase(FileAnalysisType.MalwareScan)]
    [TestCase(FileAnalysisType.Metadata)]
    public async Task Worker_ShouldIsolateAQuarantinedAnalysisAcrossRestartAndRecovery(FileAnalysisType broken)
    {
        FileCreated created;
        using (var host = CreateWorkerHost(new AnalysisAdapters
        {
            Scan = (_, _) => broken == FileAnalysisType.MalwareScan
                ? throw new InvalidOperationException("scanner crashed")
                : Task.FromResult(new MalwareScanResult(MalwareScanVerdict.Passed)),
            Extract = (_, _) => broken == FileAnalysisType.Metadata
                ? throw new InvalidOperationException("extractor crashed")
                : Task.FromResult(new MetadataExtractionResult("image")),
        }))
        {
            created = (await SeedPendingFilesAsync(host, 1)).Single();
            await PublishAsync(host, created);
            await RunUntilSettledAsync(host);
        }

        // 재시작한 Worker가 모든 메시지를 한 번씩 더 받는다. 끝난 작업도 격리된 작업도 다시 실행하지 않는다.
        foreach (var entry in await Redis.StreamRangeAsync(Stream))
            await Redis.StreamAddAsync(Stream, EventStreamCodec.Field, entry[EventStreamCodec.Field]);
        var adapters = new AnalysisAdapters();
        using var restarted = CreateWorkerHost(adapters, settings:
        [
            ("Workers:FileAnalysis:Maintenance:GracePeriod", "00:00:00"),
            ($"Workers:FileAnalysis:Executors:{broken}:Timeout", "00:00:00.001"),
        ]);
        await RunUntilSettledAsync(restarted);
        Assert.That(adapters.Scans.Concat(adapters.Extractions).Concat(adapters.Thumbnails), Is.Empty);

        var quarantined = await SingleJobAsync(restarted, await PlannedAsync(restarted, broken));
        Assert.That(quarantined.Status, Is.EqualTo(WorkerExecutionStatus.Dead));
        Assert.That(quarantined.LastErrorCode, Is.EqualTo(ErrorCodes.Job.ProcessingFailed));
        Assert.That(await Redis.StreamLengthAsync(Dlq), Is.EqualTo(1));
        var file = await QueryAsync(restarted, db => db.Files.AsNoTracking().SingleAsync());
        Assert.That(file.ScanStatus, Is.EqualTo(broken == FileAnalysisType.MalwareScan
            ? FileScanStatus.Pending : FileScanStatus.Passed));
        Assert.That(file.LatestMetadataAnalysisId.HasValue, Is.EqualTo(broken == FileAnalysisType.MalwareScan));
        Assert.That(file.LatestThumbnailAnalysisId.HasValue, Is.EqualTo(broken == FileAnalysisType.MalwareScan));

        // 멈춘 실행은 FA-03의 시간 초과 후보지만 격리를 우회해 다시 요청하지 않는다.
        await using (var scope = restarted.Services.CreateAsyncScope())
        {
            var candidates = await scope.ServiceProvider.GetRequiredService<IFileAnalysisMaintenanceReader>()
                .ReadTimedOutAsync(broken, DateTimeOffset.UtcNow, 10);
            Assert.That(candidates.Value, Has.Count.EqualTo(1));
        }
        var events = await QueryAsync(restarted, db => db.OutboxEvents.CountAsync());
        var recovered = await RecoverAnalysesAsync(restarted);
        Assert.That(recovered.TimedOutCount + recovered.RedeliveredCount + recovered.ReplannedFileCount, Is.Zero);
        Assert.That(await QueryAsync(restarted, db => db.OutboxEvents.CountAsync()), Is.EqualTo(events));
    }

    [Test]
    public async Task Worker_ShouldCancelARunningScanAndDropItsLateVerdictWhenScansAreDisabled()
    {
        var scan = new Gate();
        using var host = CreateWorkerHost(new AnalysisAdapters
        {
            Scan = async (_, ct) =>
            {
                await scan.PassAsync(ct);
                return new MalwareScanResult(MalwareScanVerdict.Malicious, "Late.Signature");
            },
        });
        await PublishAsync(host, await SeedPendingFilesAsync(host, 1));
        await host.StartAsync();
        try
        {
            await scan.Started.WaitAsync(Timeout);
            await PublishAsync(host, new MalwareScanDisabled(2, DateTimeOffset.UtcNow));
            // 검사 그룹이 검사에 묶여 있어도 계획 그룹이 취소를 처리한다.
            await UntilAsync(async () => await QueryAsync(host, db => db.Files.AnyAsync(
                file => file.ScanStatus == FileScanStatus.Skipped)));
            scan.Release();
            await UntilAsync(() => SettledAsync(host));
        }
        finally
        {
            scan.Release();
            await host.StopAsync();
        }

        var analyses = await QueryAsync(host, db => db.FileAnalyses.AsNoTracking().ToListAsync());
        var cancelled = analyses.Single(row => row.AnalysisType == FileAnalysisType.MalwareScan);
        Assert.That(cancelled.Status, Is.EqualTo(FileAnalysisStatus.Failed));
        Assert.That(cancelled.ErrorCode, Is.EqualTo(ErrorCodes.FileAnalysis.ScanDisabled));
        Assert.That(analyses.Where(row => row != cancelled).Select(row => row.Status), Is.All.EqualTo(FileAnalysisStatus.Completed));
        var file = await QueryAsync(host, db => db.Files.AsNoTracking().SingleAsync());
        Assert.That(file.ScanStatus, Is.EqualTo(FileScanStatus.Skipped));
        Assert.That(file.LatestThumbnailAnalysisId, Is.Not.Null);
        Assert.That(await QueryAsync(host, db => db.OutboxEvents.CountAsync(row => row.EventType == "FileMalwareDetected")), Is.Zero);
        Assert.That(await QueryAsync(host, db => db.AuditEvents.CountAsync()), Is.Zero);
        Assert.That((await SingleJobAsync(host, await PlannedAsync(host, FileAnalysisType.MalwareScan))).Status,
            Is.EqualTo(WorkerExecutionStatus.Succeeded));
    }

    [TestCase(null)]
    [TestCase("ANALYSIS_SCAN_INCOMPLETE")]
    public async Task Worker_ShouldAuditAMaliciousVerdictOnceAcrossDuplicateDeliveries(string? warningCode)
    {
        var adapters = new AnalysisAdapters
        {
            Scan = (_, _) => Task.FromResult(new MalwareScanResult(MalwareScanVerdict.Malicious, "Secret.Signature", warningCode)),
        };
        using var host = CreateWorkerHost(adapters);
        var created = (await SeedPendingFilesAsync(host, 1)).Single();
        await PublishAsync(host, created);
        await RunUntilSettledAsync(host);
        // 끝난 실행의 메시지를 같은 EventId와 새 EventId로 한 번씩 더 전달한다.
        foreach (var entry in await Redis.StreamRangeAsync(Stream))
            await Redis.StreamAddAsync(Stream, EventStreamCodec.Field, entry[EventStreamCodec.Field]);
        var scan = await QueryAsync(host, db => db.FileAnalyses.AsNoTracking().SingleAsync(
            row => row.AnalysisType == FileAnalysisType.MalwareScan));
        var now = DateTimeOffset.UtcNow;
        await SendAsync(EventCatalog.Map(new FileAnalysisPlanned(scan.PublicId, FileAnalysisType.MalwareScan, now, now))!.Message);
        using (var restarted = CreateWorkerHost(adapters)) await RunUntilSettledAsync(restarted);

        Assert.That(adapters.Scans, Has.Count.EqualTo(1));
        Assert.That(scan.Status, Is.EqualTo(warningCode is null ? FileAnalysisStatus.Completed : FileAnalysisStatus.Partial));
        Assert.That((await QueryAsync(host, db => db.Files.AsNoTracking().SingleAsync())).ScanStatus,
            Is.EqualTo(FileScanStatus.Malicious));
        Assert.That(await QueryAsync(host, db => db.OutboxEvents.CountAsync(row => row.EventType == "FileMalwareDetected")),
            Is.EqualTo(1));
        var audit = await QueryAsync(host, db => db.AuditEvents.AsNoTracking().SingleAsync());
        Assert.That((audit.EventType, audit.ActorType, audit.ActorUserId, audit.ActorPublicId),
            Is.EqualTo(("FILE_MALWARE_DETECTED", AuditActorType.System, null as long?, null as Guid?)));
        Assert.That((audit.SubjectType, audit.SubjectPublicId, audit.SpaceId, audit.SpacePublicId),
            Is.EqualTo(("FILE", (Guid?)created.FilePublicId, (long?)1L, (Guid?)created.SpacePublicId)));
        Assert.That(audit.OccurredAt, Is.EqualTo(scan.CompletedAt));
        using var metadata = JsonDocument.Parse(audit.MetadataJson);
        Assert.That(metadata.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetGuid()),
            Is.EquivalentTo(new Dictionary<string, Guid>
            {
                ["mountPublicId"] = created.MountPublicId, ["analysisPublicId"] = scan.PublicId,
            }));
    }

    [Test]
    public async Task Worker_ShouldRollBackTheVerdictAndAlertWhenTheDetectionAuditCannotBeSaved()
    {
        var alerts = new RecordingAuditAlerts();
        using var host = CreateWorkerHost(new AnalysisAdapters
        {
            Scan = (_, _) => Task.FromResult(new MalwareScanResult(MalwareScanVerdict.Malicious)),
        }, auditAlerts: alerts);
        var created = (await SeedPendingFilesAsync(host, 1)).Single();
        await QueryAsync(host, db => db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE audit_events ADD CONSTRAINT tmp_reject_detection CHECK (event_type <> 'FILE_MALWARE_DETECTED')"));
        try
        {
            await PublishAsync(host, created);
            await RunUntilSettledAsync(host);
        }
        finally
        {
            await QueryAsync(host, db => db.Database.ExecuteSqlRawAsync(
                "ALTER TABLE audit_events DROP CONSTRAINT tmp_reject_detection"));
        }

        var scan = await QueryAsync(host, db => db.FileAnalyses.AsNoTracking().SingleAsync(
            row => row.AnalysisType == FileAnalysisType.MalwareScan));
        Assert.That((scan.Status, scan.CompletedAt), Is.EqualTo((FileAnalysisStatus.Processing, null as DateTimeOffset?)));
        Assert.That((await QueryAsync(host, db => db.Files.AsNoTracking().SingleAsync())).ScanStatus,
            Is.EqualTo(FileScanStatus.Pending));
        Assert.That(await QueryAsync(host, db => db.AuditEvents.CountAsync()), Is.Zero);
        Assert.That(await QueryAsync(host, db => db.OutboxEvents.CountAsync(row =>
            row.EventType == "FileMalwareDetected"
            || row.EventType == "FileAnalysisCompleted" && row.AggregatePublicId == scan.PublicId)), Is.Zero);
        Assert.That(alerts.Alerts, Is.EqualTo(new[]
            { (FileAnalysisAuditKind.MalwareDetection, created.FilePublicId, scan.PublicId) }));
        Assert.That(alerts.UnconfirmedCommits, Is.Empty);
        Assert.That((await SingleJobAsync(host, await PlannedAsync(host, FileAnalysisType.MalwareScan))).Status,
            Is.EqualTo(WorkerExecutionStatus.Dead));
        // 같은 파일의 메타데이터 그룹은 영향을 받지 않는다.
        Assert.That((await QueryAsync(host, db => db.Files.AsNoTracking().SingleAsync())).LatestMetadataAnalysisId, Is.Not.Null);
    }

    [TestCase("PENDING")]
    [TestCase("PROCESSING")]
    [TestCase("FAILED")]
    public async Task Worker_ShouldGenerateAThumbnailFromTheAppliedMetadataDuringAnotherAnalysis(string latestStatus)
    {
        var adapters = new AnalysisAdapters();
        using var host = CreateWorkerHost(adapters);
        await SeedPendingFilesAsync(host, 1);
        var thumbnail = Guid.CreateVersion7();
        await QueryAsync(host, db => db.Database.ExecuteSqlAsync($$"""
            INSERT INTO file_analyses(public_id, file_id, mount_id, analysis_type, status, schema_version,
                execution_sequence, attempt, created_at, started_at, completed_at, result_json, error_code)
            VALUES ({{Guid.CreateVersion7()}}, 1, 1, 'METADATA', 'PARTIAL', 1, 1, 1, now(), now(), now(),
                    '{"magikaGroup":"image","previewKind":"IMAGE"}', 'PARTIAL_WARNING'),
                   ({{Guid.CreateVersion7()}}, 1, 1, 'METADATA', {{latestStatus}}::analysis_status_t, 1, 2, 1, now(),
                    CASE WHEN {{latestStatus}} <> 'PENDING' THEN now() END,
                    CASE WHEN {{latestStatus}} = 'FAILED' THEN now() END, NULL,
                    CASE WHEN {{latestStatus}} = 'FAILED' THEN 'ANALYSIS_TIMEOUT' END),
                   ({{thumbnail}}, 1, 1, 'THUMBNAIL', 'PENDING', 1, 1, 0, now(), NULL, NULL, NULL, NULL);
            UPDATE files SET latest_metadata_analysis_id = 1 WHERE id = 1;
            """));
        var now = DateTimeOffset.UtcNow;
        await SendAsync(EventCatalog.Map(new FileAnalysisPlanned(thumbnail, FileAnalysisType.Thumbnail, now, now))!.Message);

        await RunUntilSettledAsync(host);

        Assert.That(adapters.Thumbnails, Has.Count.EqualTo(1));
        var stored = await QueryAsync(host, db => db.FileAnalyses.AsNoTracking().SingleAsync(a => a.PublicId == thumbnail));
        Assert.That((stored.Status, stored.ErrorCode), Is.EqualTo((FileAnalysisStatus.Completed, null as string)));
        Assert.That(await QueryAsync(host, db => db.Files.Select(f => f.LatestThumbnailAnalysisId).SingleAsync()),
            Is.EqualTo(stored.Id));
    }

    [Test]
    public async Task Worker_ShouldDiscardThumbnailWhenPurgeWinsTheEntryLock()
    {
        var adapters = new AnalysisAdapters();
        using var host = CreateWorkerHost(adapters);
        await SeedTreeAsync(host, [new(1, null, "FILE", "TRASHED", 1)],
            (TrashOperationType.Trash, 1, TrashOperationStatus.Completed));
        var file = (await EntriesAsync(host)).Single();
        var thumbnail = Guid.CreateVersion7();
        var json = """{"magikaGroup":"image","previewKind":"IMAGE"}""";
        await QueryAsync(host, db => db.Database.ExecuteSqlAsync($"""
            INSERT INTO file_analyses(public_id, file_id, mount_id, analysis_type, status, schema_version,
                execution_sequence, attempt, created_at, started_at, completed_at, result_json)
            VALUES ({Guid.CreateVersion7()}, 1, 1, 'METADATA', 'COMPLETED', 1, 1, 1, now(), now(), now(), {json}::jsonb),
                   ({thumbnail}, 1, 1, 'THUMBNAIL', 'PENDING', 1, 1, 0, now(), NULL, NULL, NULL);
            UPDATE files SET latest_metadata_analysis_id = 1 WHERE id = 1;
            """));

        // 영구 삭제가 먼저 행을 잠갔지만 아직 커밋하지 않아 검사 시점에는 TRASHED가 보인다.
        await using var connection = new NpgsqlConnection(_postgres.GetConnectionString());
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var purge = new NpgsqlCommand("""
            INSERT INTO trash_operations (id, public_id, space_id, mount_id, requested_by_user_id, operation_type,
                target_type, file_id, status, created_at, updated_at)
                VALUES (2, @op, 1, 1, 1, 'PURGE', 'FILE', 1, 'PENDING', now(), now());
            UPDATE directory_entries SET lifecycle_status = 'PURGING', trash_operation_id = 2, version = version + 1 WHERE id = 1;
            """, connection, transaction);
        purge.Parameters.AddWithValue("op", Guid.CreateVersion7());
        await purge.ExecuteNonQueryAsync();
        var now = DateTimeOffset.UtcNow;
        var message = EventCatalog.Map(new FileAnalysisPlanned(thumbnail, FileAnalysisType.Thumbnail, now, now))!.Message;
        await SendAsync(message);
        var processing = Runner(host, Consumers.Metadata).ConsumeAsync(default);
        try
        {
            await UntilAsync(() => QueryAsync(host, db => db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT 1 FROM pg_stat_activity WHERE {connection.ProcessID} = ANY(pg_blocking_pids(pid))) AS "Value"
                """).SingleAsync()));
            Assert.That(adapters.Thumbnails, Has.Count.EqualTo(1));
        }
        finally
        {
            await transaction.CommitAsync();
            await processing.WaitAsync(Timeout);
        }

        var stored = await QueryAsync(host, db => db.FileAnalyses.SingleAsync(a => a.PublicId == thumbnail));
        Assert.That((stored.Status, stored.ErrorCode), Is.EqualTo((FileAnalysisStatus.Failed, ErrorCodes.FileAnalysis.TargetUnavailable)));
        Assert.That(await QueryAsync(host, db => db.Files.Select(f => f.LatestThumbnailAnalysisId).SingleAsync()), Is.Null);
        Assert.That(adapters.DeletedThumbnails, Is.EqualTo(new[] { $"derived/{file.PublicId:N}/{thumbnail:N}" }));
        Assert.That((await JobAsync(host, message.EventId, Consumers.Metadata))!.Status, Is.EqualTo(WorkerExecutionStatus.Succeeded));
        Assert.That(await PendingAsync(Consumers.Metadata), Is.Zero);
    }

    [Test]
    public async Task Worker_ShouldPlanOnlyMetadataWhileScansAreDisabled()
    {
        var adapters = new AnalysisAdapters();
        using var host = CreateWorkerHost(adapters, scanEnabled: false);
        await PublishAsync(host, await SeedPendingFilesAsync(host, 1));

        await RunUntilSettledAsync(host);

        Assert.That(await QueryAsync(host, db => db.FileAnalyses.Select(row => row.AnalysisType).ToListAsync()),
            Is.EquivalentTo(new[] { FileAnalysisType.Metadata, FileAnalysisType.Thumbnail }));
        Assert.That((await QueryAsync(host, db => db.Files.AsNoTracking().SingleAsync())).ScanStatus,
            Is.EqualTo(FileScanStatus.Skipped));
        Assert.That(await QueryAsync(host, db => db.WorkerJobExecutions.CountAsync(
            job => job.ConsumerGroup == Consumers.MalwareScan)), Is.Zero);
        Assert.That(adapters.Scans, Is.Empty);
    }

    [TestCase("\"analysisType\":\"METADATA\"", "\"analysisType\":\"AI_METADATA\"", Consumers.FileAnalysis)]
    [TestCase("\"analysisType\":\"METADATA\"", "\"unknown\":null", Consumers.FileAnalysis)]
    [TestCase("", "", Consumers.Metadata)]
    public async Task Worker_ShouldQuarantineAMisroutedAnalysisInOneGroupWithoutRunningIt(
        string original, string replacement, string expectedGroup)
    {
        // 저장된 실행은 검사인데 메시지는 메타데이터이거나, 유형을 읽을 수 없다.
        var adapters = new AnalysisAdapters();
        using var host = CreateWorkerHost(adapters);
        await SeedPendingFilesAsync(host, 1);
        var analysis = Guid.CreateVersion7();
        await QueryAsync(host, db => db.Database.ExecuteSqlAsync($"""
            INSERT INTO file_analyses(public_id, file_id, mount_id, analysis_type, status, schema_version,
                execution_sequence, attempt, created_at)
            VALUES ({analysis}, 1, 1, 'MALWARE_SCAN', 'PENDING', 1, 1, 0, now())
            """));
        var now = DateTimeOffset.UtcNow;
        var message = EventCatalog.Map(new FileAnalysisPlanned(analysis, FileAnalysisType.Metadata, now, now))!.Message;
        var encoded = EventStreamCodec.Encode(message);
        await Redis.StreamAddAsync(Stream, EventStreamCodec.Field,
            original.Length == 0 ? encoded : encoded.Replace(original, replacement));

        await RunUntilSettledAsync(host);

        var job = await QueryAsync(host, db => db.WorkerJobExecutions.AsNoTracking().SingleAsync());
        Assert.That(job.ConsumerGroup, Is.EqualTo(expectedGroup));
        Assert.That(job.Status, Is.EqualTo(WorkerExecutionStatus.Dead));
        Assert.That(job.LastErrorCode, Is.EqualTo(ErrorCodes.Job.SchemaUnsupported));
        using var letter = JsonDocument.Parse((await Redis.StreamRangeAsync(Dlq)).Single()["failure"].ToString());
        Assert.That(letter.RootElement.GetProperty("consumerGroup").GetString(), Is.EqualTo(expectedGroup));
        Assert.That(adapters.Scans.Concat(adapters.Extractions).Concat(adapters.Thumbnails), Is.Empty);
        var stored = await QueryAsync(host, db => db.FileAnalyses.AsNoTracking().SingleAsync());
        Assert.That((stored.Status, stored.Attempt, stored.JobId), Is.EqualTo((FileAnalysisStatus.Pending, 0, null as Guid?)));
    }

    [Test]
    public async Task Worker_ShouldReplanAFileWhoseCreationEventWasNeverRecorded()
    {
        using var host = CreateWorkerHost(settings:
        [
            ("Workers:FileAnalysis:Maintenance:Interval", "00:00:00.200"),
            ("Workers:FileAnalysis:Maintenance:GracePeriod", "00:00:00"),
        ]);
        var created = (await SeedPendingFilesAsync(host, 1)).Single();
        await host.StartAsync();
        try
        {
            await UntilAsync(async () => await QueryAsync(host, db => db.Files.AnyAsync(
                file => file.LatestThumbnailAnalysisId != null && file.ScanStatus == FileScanStatus.Passed)));
            await UntilAsync(() => SettledAsync(host));
        }
        finally { await host.StopAsync(); }

        await AssertAnalyzedAsync(host, created);
    }

    private static async Task<FileCreated[]> SeedPendingFilesAsync(IHost host, int count)
    {
        var now = DateTimeOffset.UtcNow.AddMinutes(-1);
        var (space, mount) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var files = Enumerable.Range(1, count).Select(_ => Guid.CreateVersion7()).ToArray();
        await QueryAsync(host, db => db.Database.ExecuteSqlAsync($"""
            INSERT INTO users (id, public_id, email, normalized_email, password_hash, created_at, updated_at)
                VALUES (1, {Guid.CreateVersion7()}, 'worker@example.test', 'worker@example.test', 'unused', {now}, {now});
            INSERT INTO spaces (id, public_id, owner_user_id, name, created_at, updated_at)
                VALUES (1, {space}, 1, 'Test', {now}, {now});
            INSERT INTO mounts (id, public_id, space_id, name, visibility, created_at, updated_at)
                VALUES (1, {mount}, 1, 'Test', 'PRIVATE', {now}, {now});
            INSERT INTO directory_entries (id, public_id, space_id, mount_id, entry_type, name, normalized_name,
                lifecycle_status, created_by_user_id, version, created_at, updated_at)
                SELECT n, id, 1, 1, 'FILE', 'photo-' || n, 'PHOTO-' || n, 'ACTIVE', 1, 1, {now}, {now}
                FROM unnest({files}) WITH ORDINALITY AS file(id, n);
            INSERT INTO files (id, mount_id, storage_provider, storage_object_key, size_bytes, scan_status)
                SELECT n, 1, 'local', 'objects/' || n, 10, 'PENDING' FROM generate_series(1, {count}) AS n;
            """));
        return files.Select(id => new FileCreated(id, 1, space, mount, now)).ToArray();
    }

    private static Task<OutboxEventEntity> PlannedAsync(IHost host, FileAnalysisType type) =>
        QueryAsync(host, async db =>
        {
            var analysis = await db.FileAnalyses.Where(row => row.AnalysisType == type).Select(row => row.PublicId).SingleAsync();
            return await db.OutboxEvents.AsNoTracking().SingleAsync(
                row => row.EventType == "FileAnalysisPlanned" && row.AggregatePublicId == analysis);
        });

    /// <summary>이벤트 하나의 실행 이력은 담당 그룹에만 한 건 있어야 한다.</summary>
    private static Task<WorkerJobExecutionEntity> SingleJobAsync(IHost host, OutboxEventEntity source) =>
        QueryAsync(host, db => db.WorkerJobExecutions.AsNoTracking().SingleAsync(job => job.SourceEventId == source.EventId));

    private static async Task AssertAnalyzedAsync(IHost host, FileCreated created)
    {
        var analyses = await QueryAsync(host, db => db.FileAnalyses.AsNoTracking().ToListAsync());
        Assert.That(analyses.Select(row => row.AnalysisType), Is.EquivalentTo(Enum.GetValues<FileAnalysisType>()));
        Assert.That(analyses.Select(row => (row.Status, row.Attempt)), Is.All.EqualTo((FileAnalysisStatus.Completed, 1)));
        var jobs = await QueryAsync(host, db => db.WorkerJobExecutions.AsNoTracking()
            .Where(job => job.JobType == "FileAnalysisPlanned").Select(job => (Guid?)job.JobId).ToListAsync());
        Assert.That(jobs, Is.EquivalentTo(analyses.Select(row => row.JobId)));

        var file = await QueryAsync(host, db => db.Files.AsNoTracking().Include(row => row.Entry)
            .SingleAsync(row => row.Entry.PublicId == created.FilePublicId));
        Assert.That(file.ScanStatus, Is.EqualTo(FileScanStatus.Passed));
        Assert.That(file.LatestMetadataAnalysisId,
            Is.EqualTo(analyses.Single(row => row.AnalysisType == FileAnalysisType.Metadata).Id));
        Assert.That(file.LatestThumbnailAnalysisId,
            Is.EqualTo(analyses.Single(row => row.AnalysisType == FileAnalysisType.Thumbnail).Id));
        Assert.That(file.Entry.Version, Is.EqualTo(3), "The verdict and the automatic tag each raise the version once.");
        var tag = await QueryAsync(host, db => (from link in db.FileTags join tag in db.Tags on link.TagId equals tag.Id
            where link.FileId == file.Id select tag.AutoTagKey).SingleAsync());
        Assert.That(tag, Is.EqualTo("magika:image"));
    }
}
