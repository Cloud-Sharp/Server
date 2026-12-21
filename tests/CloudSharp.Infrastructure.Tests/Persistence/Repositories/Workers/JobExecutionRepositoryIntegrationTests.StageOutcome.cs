using System.Data;
using CloudSharp.Core.Abstractions.Persistence.Workers;
using CloudSharp.Core.Domain.Workers;
using CloudSharp.Core.Messaging;
using CloudSharp.Core.UseCases.Notifications;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Entities;
using Dapper;
using Npgsql;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Workers;

// RP-59 StageOutcomeAsync: 알림 트랜잭션의 SUCCEEDED·FAILED 등록, UnitOfWork 저장, 잘못된 입력 거절.
public sealed partial class JobExecutionRepositoryIntegrationTests
{
    /// <summary>RecordTransactional이 만들 수 없는 이력이다.</summary>
    public enum InvalidOutcome
    {
        Processing,
        Dead,
        SecondAttempt,
        PersistedId,
    }

    [Test]
    public async Task StageOutcomeAsync_RP_59_DB_01_WithoutActiveTransaction_ShouldThrowWithoutRow()
    {
        var key = JobExecutionTestValues.NotificationKey(JobExecutionTestValues.PublicId(1));
        var delivery = JobExecutionTestValues.NotificationDelivery(key);
        var execution = WorkerJobExecution.RecordTransactional(
            delivery,
            JobExecutionTestValues.PublicId(11),
            JobExecutionTestDatabase.ClockNow,
            JobExecutionTestDatabase.ClockNow.AddSeconds(5),
            resultJson: """{"ok":true}""");
        Assert.That(execution.IsSuccess, Is.True, execution.ToString());

        await using var scope = database!.CreateScope();
        var call = await PortCall.CaptureAsync(ct => scope.Executions.StageOutcomeAsync(execution.Value, ct));
        call.RequireException<InvalidOperationException>();
        var saved = await scope.UnitOfWork.SaveChangesAsync();
        Assert.That(saved.IsSuccess, Is.True, saved.ToString());
        Assert.That(await database!.CountRowsForKeyAsync(key), Is.Zero);
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task StageOutcomeAsync_RP_59_DB_02_Succeeded_ShouldInsertInputTimesOnSave(bool withResultJson)
    {
        var key = JobExecutionTestValues.NotificationKey(JobExecutionTestValues.PublicId(1));
        var delivery = JobExecutionTestValues.NotificationDelivery(
            key, jobVersion: 2);
        var baseTime = new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero);
        var startedAt = baseTime.Microsecond(123456);
        var completedAt = baseTime.AddSeconds(5).Microsecond(654321);
        var jobId = JobExecutionTestValues.PublicId(11);
        var resultJson = withResultJson ? """{"filesScanned":3,"ok":true}""" : null;
        var execution = WorkerJobExecution.RecordTransactional(
            delivery, jobId, startedAt, completedAt, resultJson: resultJson);
        Assert.That(execution.IsSuccess, Is.True, execution.ToString());

        await using var scope = database!.CreateScope();
        await using var observer = await database.OpenConnectionAsync();
        Captured<JobExecutionRead> lockCall = null!;
        CapturedResult stageCall = null!;
        Captured<int> saveCall = null!;
        long sameTransactionBefore = -1;
        long sameTransactionAfter = -1;
        int observerBefore = -1;
        int observerAfter = -1;
        var executed = await scope.Executor.ExecuteAsync(async ct =>
        {
            lockCall = await PortCall.CaptureAsync(
                token => scope.Executions.LockAndReadAsync(key, token), ct);
            if (lockCall.Result is not { IsSuccess: true })
            {
                return PortCall.Rollback();
            }

            stageCall = await PortCall.CaptureAsync(
                token => scope.Executions.StageOutcomeAsync(execution.Value, token), ct);
            if (stageCall.Result is not { IsSuccess: true })
            {
                return PortCall.Rollback();
            }

            sameTransactionBefore = await CountInCurrentTransactionAsync(scope, key, ct);
            observerBefore = await CountOnConnectionAsync(observer, key, ct);
            saveCall = await PortCall.CaptureAsync(token => scope.UnitOfWork.SaveChangesAsync(token), ct);
            if (saveCall.Result is not { IsSuccess: true })
            {
                return PortCall.Rollback();
            }

            sameTransactionAfter = await CountInCurrentTransactionAsync(scope, key, ct);
            observerAfter = await CountOnConnectionAsync(observer, key, ct);
            return sameTransactionAfter == 1 && observerAfter == 0
                ? PortCall.Commit()
                : PortCall.Rollback();
        }, IsolationLevel.ReadCommitted);
        Assert.That(executed.IsSuccess, Is.True, executed.ToString());

        var lockRead = lockCall.Value();
        Assert.That(lockRead.Execution, Is.Null);
        stageCall.RequireSuccess();
        saveCall.RequireSuccess();
        Assert.Multiple(() =>
        {
            Assert.That(sameTransactionBefore, Is.Zero);
            Assert.That(sameTransactionAfter, Is.EqualTo(1));
            Assert.That(observerBefore, Is.Zero);
            Assert.That(observerAfter, Is.Zero);
        });

        var row = await database.FindRowAsync(key);
        Assert.That(row, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(row!.Id, Is.GreaterThan(0));
            Assert.That(row.Status, Is.EqualTo(JobExecutionStatusLabels.Succeeded));
            Assert.That(row.Attempt, Is.EqualTo(1));
        });
        JobExecutionTestAssertions.AssertTimestampEqual(startedAt, row!.StartedAt, "started_at");
        JobExecutionTestAssertions.AssertTimestampEqual(startedAt, row.HeartbeatAt, "heartbeat_at");
        JobExecutionTestAssertions.AssertTimestampEqual(completedAt, row.CompletedAt, "completed_at");
        Assert.Multiple(() =>
        {
            Assert.That(row.LeaseExpiresAt, Is.Null);
            Assert.That(row.FailureId, Is.Null);
            Assert.That(row.LastErrorCode, Is.Null);
            Assert.That(row.DlqMessageId, Is.Null);
        });
        JobExecutionTestAssertions.AssertJsonEqual(resultJson, row.ResultJson, "result_json");
        Assert.That(row.ResultJson is null, Is.EqualTo(!withResultJson));

        await using var readerScope = database.CreateScope();
        var readCall = await PortCall.CaptureAsync(ct => readerScope.Executions.ReadAsync(key, ct));
        var read = readCall.Value();
        Assert.That(read.Execution, Is.Not.Null);
        JobExecutionTestAssertions.AssertMatchesRow(read.Execution!, row);
        JobExecutionTestAssertions.AssertEquivalentExecution(execution.Value, read.Execution!, compareId: false);
        Assert.Multiple(() =>
        {
            Assert.That(read.Execution!.Id, Is.GreaterThan(0));
            Assert.That(read.Execution.JobId, Is.EqualTo(jobId));
            Assert.That(read.Execution.Delivery, Is.EqualTo(delivery));
            Assert.That(read.Execution.Status, Is.EqualTo(JobExecutionStatus.Succeeded));
            Assert.That(read.Execution.Attempt, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task StageOutcomeAsync_RP_59_DB_03_Failed_ShouldInsertFailureColumns()
    {
        var key = JobExecutionTestValues.NotificationKey(JobExecutionTestValues.PublicId(1));
        var delivery = JobExecutionTestValues.NotificationDelivery(key);
        var startedAt = new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero).Microsecond(123456);
        var completedAt = startedAt.AddSeconds(5).Microsecond(654321);
        var jobId = JobExecutionTestValues.PublicId(11);
        var errorCode = JobExecutionTestValues.DefaultFailureCode;
        var execution = WorkerJobExecution.RecordTransactional(
            delivery, jobId, startedAt, completedAt, errorCode: errorCode);
        Assert.That(execution.IsSuccess, Is.True, execution.ToString());
        var failureId = execution.Value.FailureId;
        Assert.That(failureId, Is.Not.Null);

        await using var scope = database!.CreateScope();
        Captured<JobExecutionRead> lockCall = null!;
        CapturedResult stageCall = null!;
        Captured<int> saveCall = null!;
        var executed = await scope.Executor.ExecuteAsync(async ct =>
        {
            lockCall = await PortCall.CaptureAsync(
                token => scope.Executions.LockAndReadAsync(key, token), ct);
            if (lockCall.Result is not { IsSuccess: true })
            {
                return PortCall.Rollback();
            }

            stageCall = await PortCall.CaptureAsync(
                token => scope.Executions.StageOutcomeAsync(execution.Value, token), ct);
            if (stageCall.Result is not { IsSuccess: true })
            {
                return PortCall.Rollback();
            }

            saveCall = await PortCall.CaptureAsync(token => scope.UnitOfWork.SaveChangesAsync(token), ct);
            return saveCall.Result is { IsSuccess: true } ? PortCall.Commit() : PortCall.Rollback();
        }, IsolationLevel.ReadCommitted);
        Assert.That(executed.IsSuccess, Is.True, executed.ToString());
        Assert.That(lockCall.Value().Execution, Is.Null);
        stageCall.RequireSuccess();
        saveCall.RequireSuccess();

        var row = await database.FindRowAsync(key);
        Assert.That(row, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(row!.Status, Is.EqualTo(JobExecutionStatusLabels.Failed));
            Assert.That(row.Attempt, Is.EqualTo(1));
            Assert.That(row.FailureId, Is.EqualTo(failureId));
            Assert.That(row.LastErrorCode, Is.EqualTo(errorCode));
            Assert.That(row.ResultJson, Is.Null);
            Assert.That(row.LeaseExpiresAt, Is.Null);
            Assert.That(row.DlqMessageId, Is.Null);
        });
        JobExecutionTestAssertions.AssertTimestampEqual(startedAt, row!.StartedAt, "started_at");
        JobExecutionTestAssertions.AssertTimestampEqual(startedAt, row.HeartbeatAt, "heartbeat_at");
        JobExecutionTestAssertions.AssertTimestampEqual(completedAt, row.CompletedAt, "completed_at");
    }

    [TestCase(TransactionEnding.Commit)]
    [TestCase(TransactionEnding.Rollback)]
    public async Task StageOutcomeAsync_RP_59_DB_04_WithNotification_ShouldCommitOrRollBackTogether(
        TransactionEnding ending)
    {
        var userPublicId = JobExecutionTestValues.PublicId(50);
        var spacePublicId = JobExecutionTestValues.PublicId(51);
        var eventId = JobExecutionTestValues.PublicId(52);
        var baseTime = JobExecutionTestValues.BaseTime;
        await using (var seedSql = await database!.OpenConnectionAsync())
        {
            await seedSql.ExecuteAsync("""
                INSERT INTO users (public_id, email, normalized_email, password_hash, created_at, updated_at)
                VALUES (@UserPublicId, 'worker-job@example.com', 'WORKER-JOB@EXAMPLE.COM', 'test-hash', @Now, @Now);
                INSERT INTO spaces (public_id, owner_user_id, name, created_at, updated_at)
                SELECT @SpacePublicId, id, 'Worker job space', @Now, @Now
                FROM users WHERE public_id = @UserPublicId;
                """, new { UserPublicId = userPublicId, SpacePublicId = spacePublicId, Now = baseTime });
        }

        var message = new StreamEvent(
            eventId,
            "SpaceMemberSuspended",
            1,
            baseTime.AddSeconds(1),
            "SpaceMembership",
            JobExecutionTestValues.PublicId(53),
            new EventHeaders(),
            new EventPayload(
                AggregateVersion: 1,
                SpacePublicId: spacePublicId,
                UserPublicId: userPublicId));
        Assert.That(EventCatalog.IsValid(message, EventCatalog.Routes["SpaceMemberSuspended"]), Is.True);
        var plan = NotificationProjection.Plan(message);
        Assert.That(plan, Is.Not.Null);
        Assert.That(plan!.Type, Is.EqualTo("SPACE_MEMBER_SUSPENDED"));
        var notificationPlan = plan!;

        var key = JobExecutionTestValues.NotificationKey(eventId);
        var delivery = JobExecutionTestValues.NotificationDelivery(
            key, jobType: "SpaceMemberSuspended", jobVersion: 1);
        var startedAt = JobExecutionTestDatabase.ClockNow;
        var execution = WorkerJobExecution.RecordTransactional(
            delivery,
            JobExecutionTestValues.PublicId(11),
            startedAt,
            startedAt.AddSeconds(5),
            resultJson: """{"notified":1}""");
        Assert.That(execution.IsSuccess, Is.True, execution.ToString());

        await using var scope = database.CreateScope();
        Captured<JobExecutionRead> lockCall = null!;
        CapturedResult notificationCall = null!;
        CapturedResult outcomeCall = null!;
        Captured<int> saveCall = null!;
        var executed = await scope.Executor.ExecuteAsync(async ct =>
        {
            lockCall = await PortCall.CaptureAsync(
                token => scope.Executions.LockAndReadAsync(key, token), ct);
            if (lockCall.Result is not { IsSuccess: true })
            {
                return PortCall.Rollback();
            }

            notificationCall = await PortCall.CaptureAsync(
                token => scope.Notifications.StageAsync(message, notificationPlan, JobExecutionTestDatabase.ClockNow, token), ct);
            if (notificationCall.Result is not { IsSuccess: true })
            {
                return PortCall.Rollback();
            }

            outcomeCall = await PortCall.CaptureAsync(
                token => scope.Executions.StageOutcomeAsync(execution.Value, token), ct);
            if (outcomeCall.Result is not { IsSuccess: true })
            {
                return PortCall.Rollback();
            }

            saveCall = await PortCall.CaptureAsync(token => scope.UnitOfWork.SaveChangesAsync(token), ct);
            if (saveCall.Result is not { IsSuccess: true })
            {
                return PortCall.Rollback();
            }

            return ending == TransactionEnding.Commit ? PortCall.Commit() : PortCall.Rollback();
        }, IsolationLevel.ReadCommitted);
        Assert.That(executed.IsSuccess, Is.EqualTo(ending == TransactionEnding.Commit), executed.ToString());
        Assert.That(lockCall.Value().Execution, Is.Null);
        notificationCall.RequireSuccess();
        outcomeCall.RequireSuccess();
        saveCall.RequireSuccess();

        if (ending == TransactionEnding.Rollback)
        {
            var notifications = await database!.CountNotificationsAsync(eventId);
            var userNotifications = await database.CountNotificationsForUserAsync(userPublicId, eventId);
            var executionRows = await database.CountRowsForKeyAsync(key);
            Assert.Multiple(() =>
            {
                Assert.That(notifications, Is.Zero);
                Assert.That(userNotifications, Is.Zero);
                Assert.That(executionRows, Is.Zero);
            });
            await using var rereadScope = database.CreateScope();
            var reread = await PortCall.InTransactionAsync(
                rereadScope, ct => rereadScope.Executions.LockAndReadAsync(key, ct));
            Assert.That(reread.Value().Execution, Is.Null);
            return;
        }

        var committedNotifications = await database!.CountNotificationsAsync(eventId);
        var committedUserNotifications = await database.CountNotificationsForUserAsync(userPublicId, eventId);
        var committedRows = await database.CountRowsForKeyAsync(key);
        Assert.Multiple(() =>
        {
            Assert.That(committedNotifications, Is.EqualTo(1));
            Assert.That(committedUserNotifications, Is.EqualTo(1));
            Assert.That(committedRows, Is.EqualTo(1));
        });
        await using (var checkSql = await database.OpenConnectionAsync())
        {
            var type = await checkSql.QuerySingleAsync<string>(
                "SELECT type FROM notifications WHERE source_event_id = @EventId", new { EventId = eventId });
            Assert.That(type, Is.EqualTo("SPACE_MEMBER_SUSPENDED"));
        }

        var row = await database.FindRowAsync(key);
        Assert.That(row, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(row!.Status, Is.EqualTo(JobExecutionStatusLabels.Succeeded));
            Assert.That(row.Attempt, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task StageOutcomeAsync_RP_59_DB_05_CommittedKey_ShouldFailSaveWithoutOverwriting()
    {
        var key = JobExecutionTestValues.NotificationKey(JobExecutionTestValues.PublicId(1));
        var jobId1 = JobExecutionTestValues.PublicId(11);
        var startedAt = JobExecutionTestValues.BaseTime;
        var seed = JobExecutionSeeds.Succeeded(
            key,
            jobId1,
            startedAt,
            startedAt.AddSeconds(5),
            startedAt.AddSeconds(10),
            """{"ok":true}""",
            consumerName: JobExecutionTestValues.NotificationConsumer,
            jobType: JobExecutionTestValues.NotificationJobType,
            jobVersion: JobExecutionTestValues.NotificationJobVersion);
        var before = await database!.SeedAsync(seed);

        var delivery = JobExecutionTestValues.NotificationDelivery(
            key, sourceMessageId: JobExecutionTestValues.TrashNextMessageId);
        var failed = WorkerJobExecution.RecordTransactional(
            delivery,
            JobExecutionTestValues.PublicId(12),
            JobExecutionTestDatabase.ClockNow,
            JobExecutionTestDatabase.ClockNow.AddSeconds(5),
            errorCode: JobExecutionTestValues.DefaultFailureCode);
        Assert.That(failed.IsSuccess, Is.True, failed.ToString());
        Assert.That(failed.Value.FailureId, Is.Not.Null);

        await using var scope = database.CreateScope();
        CapturedResult stageCall = null!;
        Captured<int> saveCall = null!;
        var executed = await scope.Executor.ExecuteAsync(async ct =>
        {
            stageCall = await PortCall.CaptureAsync(
                token => scope.Executions.StageOutcomeAsync(failed.Value, token), ct);
            saveCall = await PortCall.CaptureAsync(token => scope.UnitOfWork.SaveChangesAsync(token), ct);
            return PortCall.Rollback();
        }, IsolationLevel.ReadCommitted);
        Assert.That(executed.IsFailed, Is.True);
        stageCall.RequireSuccess();
        var failure = saveCall.RequireFailure();
        var constraint = failure.Errors.OfType<DbConstraintViolationError>().SingleOrDefault();
        Assert.That(constraint, Is.Not.Null, failure.ToString());
        Assert.Multiple(() =>
        {
            Assert.That(constraint!.Kind, Is.EqualTo(DbConstraintKind.Unique));
            Assert.That(constraint.ConstraintName, Does.Contain("source_event_id_consumer_group").IgnoreCase);
        });

        var rows = await database.ReadRowsAsync();
        Assert.That(rows, Has.Count.EqualTo(1));
        JobExecutionTestAssertions.AssertRowsEqual(before, rows[0]);
        Assert.That(rows[0].JobId, Is.EqualTo(jobId1));
    }

    [TestCase(InvalidOutcome.Processing)]
    [TestCase(InvalidOutcome.Dead)]
    [TestCase(InvalidOutcome.SecondAttempt)]
    [TestCase(InvalidOutcome.PersistedId)]
    public async Task StageOutcomeAsync_RP_59_DB_06_InvalidExecution_ShouldThrowArgumentExceptionWithoutStaging(
        InvalidOutcome outcome)
    {
        var key = JobExecutionTestValues.NotificationKey(JobExecutionTestValues.PublicId(1));
        var delivery = JobExecutionTestValues.NotificationDelivery(key);
        var startedAt = JobExecutionTestValues.BaseTime;
        var heartbeatAt = startedAt.AddSeconds(5);
        var leaseExpiresAt = heartbeatAt.AddSeconds(60);
        var completedAt = heartbeatAt.AddSeconds(5);
        var jobId = JobExecutionTestValues.PublicId(11);
        var failureId = JobExecutionTestValues.PublicId(31);
        var execution = outcome switch
        {
            InvalidOutcome.Processing => WorkerJobExecution.Reconstitute(
                0, jobId, delivery, JobExecutionStatus.Processing, 1, startedAt, heartbeatAt, leaseExpiresAt,
                null, null, null, null, null),
            InvalidOutcome.Dead => WorkerJobExecution.Reconstitute(
                0, jobId, delivery, JobExecutionStatus.Dead, 1, startedAt, heartbeatAt, null, completedAt,
                null, failureId, JobExecutionTestValues.DefaultFailureCode, JobExecutionTestValues.LegacyDeadLetterId),
            InvalidOutcome.SecondAttempt => WorkerJobExecution.Reconstitute(
                0, jobId, delivery, JobExecutionStatus.Succeeded, 2, startedAt, heartbeatAt, null, completedAt,
                """{"ok":true}""", null, null, null),
            InvalidOutcome.PersistedId => WorkerJobExecution.Reconstitute(
                37, jobId, delivery, JobExecutionStatus.Succeeded, 1, startedAt, heartbeatAt, null, completedAt,
                """{"ok":true}""", null, null, null),
            _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, null),
        };

        await using var scope = database!.CreateScope();
        Captured<JobExecutionRead> lockCall = null!;
        CapturedResult stageCall = null!;
        Captured<int> saveCall = null!;
        int trackedExecutions = -1;
        var executed = await scope.Executor.ExecuteAsync(async ct =>
        {
            lockCall = await PortCall.CaptureAsync(
                token => scope.Executions.LockAndReadAsync(key, token), ct);
            if (lockCall.Result is not { IsSuccess: true })
            {
                return PortCall.Rollback();
            }

            stageCall = await PortCall.CaptureAsync(
                token => scope.Executions.StageOutcomeAsync(execution, token), ct);
            trackedExecutions = scope.Context.ChangeTracker.Entries<WorkerJobExecutionEntity>().Count();
            saveCall = await PortCall.CaptureAsync(token => scope.UnitOfWork.SaveChangesAsync(token), ct);
            return lockCall.Result is { IsSuccess: true } && saveCall.Result is { IsSuccess: true }
                ? PortCall.Commit()
                : PortCall.Rollback();
        }, IsolationLevel.ReadCommitted);
        Assert.That(executed.IsSuccess, Is.True, executed.ToString());
        Assert.That(lockCall.Value().Execution, Is.Null);
        stageCall.RequireException<ArgumentException>();
        saveCall.RequireSuccess();
        var remainingRows = await database.CountRowsForKeyAsync(key);
        Assert.Multiple(() =>
        {
            Assert.That(trackedExecutions, Is.Zero);
            Assert.That(remainingRows, Is.Zero);
        });
    }

    private static async Task<long> CountInCurrentTransactionAsync(
        JobExecutionScope scope, JobExecutionKey key, CancellationToken cancellationToken)
    {
        var counts = await scope.QuerySqlAsync<long>("""
            SELECT COUNT(*)::bigint
            FROM worker_job_executions
            WHERE source_event_id = @EventId AND consumer_group = @Group
            """, new { EventId = key.SourceEventId, Group = key.ConsumerGroup }, cancellationToken);
        return counts.Single();
    }

    private static Task<int> CountOnConnectionAsync(
        NpgsqlConnection connection, JobExecutionKey key, CancellationToken cancellationToken) =>
        connection.ExecuteScalarAsync<int>(new CommandDefinition("""
            SELECT COUNT(*)
            FROM worker_job_executions
            WHERE source_event_id = @EventId AND consumer_group = @Group
            """, new { EventId = key.SourceEventId, Group = key.ConsumerGroup }, cancellationToken: cancellationToken));
}
