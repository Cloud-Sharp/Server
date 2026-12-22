using System.Text.Json;
using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.TrashOperations.Event;
using CloudSharp.Core.Messaging;
using CloudSharp.Core.UseCases;
using CloudSharp.Core.UseCases.Notifications.Dtos;
using CloudSharp.Core.UseCases.Notifications.Projections;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Entities;
using FluentResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NUnit.Framework;

namespace CloudSharp.Worker.IntegrationTests;

public sealed partial class ConsumerGroupTests
{
    [Test]
    public async Task ConsumeAsync_ShouldRollBackSavedNotificationAndQuarantineOnceWithHandlerCode()
    {
        var calls = 0;
        using var host = CreateHost(customize: services =>
            services.AddScoped<IUseCase<ProjectNotificationsCommand, ProjectNotificationsResultDto>>(provider =>
                new FailAfterSave(provider.GetRequiredService<ProjectNotificationsUseCase>(),
                    provider.GetRequiredService<IUnitOfWork>(), () => calls++)));
        var user = Guid.CreateVersion7();
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO users (public_id, email, normalized_email, password_hash, created_at, updated_at)
                VALUES ({user}, 'recipient@example.test', 'recipient@example.test', 'unused', now(), now())
            """);
        var notice = EventCatalog.Map(new TreePurged(Guid.CreateVersion7(), Guid.CreateVersion7(),
            Guid.CreateVersion7(), user, DateTimeOffset.UtcNow))!.Message;
        await SendAsync(notice);
        await SendAsync(notice);
        await Runner(host, Consumers.Notification).ConsumeAsync(default);
        Assert.That(calls, Is.EqualTo(1));
        Assert.That(await db.Notifications.CountAsync(), Is.Zero);
        var row = await db.WorkerJobExecutions.AsNoTracking().SingleAsync();
        Assert.That(row.Status, Is.EqualTo(WorkerExecutionStatus.Dead));
        Assert.That(row.LastErrorCode, Is.EqualTo(ErrorCodes.Trash.InvalidState));
        Assert.That(row.LeaseExpiresAt, Is.Null);
        var copy = (await Redis.StreamRangeAsync(Dlq)).Single();
        using var doc = JsonDocument.Parse(copy["failure"].ToString());
        Assert.That(doc.RootElement.GetProperty("errorCode").GetString(), Is.EqualTo(row.LastErrorCode));
        Assert.That(await PendingAsync(Consumers.Notification), Is.Zero);
    }

    private sealed class FailAfterSave(ProjectNotificationsUseCase projection, IUnitOfWork unit, Action recorded)
        : IUseCase<ProjectNotificationsCommand, ProjectNotificationsResultDto>
    {
        public async Task<Result<ProjectNotificationsResultDto>> ExecuteAsync(
            ProjectNotificationsCommand input, CancellationToken cancellationToken = default)
        {
            var projected = await projection.ExecuteAsync(input, cancellationToken);
            if (projected.IsFailed) return projected;
            var saved = await unit.SaveChangesAsync(cancellationToken);
            if (saved.Value == 1) recorded();
            return Result.Fail<ProjectNotificationsResultDto>(
                new Error("rejected").WithMetadata(CloudSharpError.ErrorCodeMetadataKey, ErrorCodes.Trash.InvalidState));
        }
    }

    [Test]
    public async Task Migration_ShouldRejectLiveRowsAndPreserveCompletedNotifications()
    {
        await using var connection = new NpgsqlConnection(_postgres.GetConnectionString());
        await connection.OpenAsync();
        var schema = await File.ReadAllTextAsync(Path.Combine(TestContext.CurrentContext.TestDirectory, "add_event_consumers.sql"));
        var upgrade = await File.ReadAllTextAsync(Path.Combine(TestContext.CurrentContext.TestDirectory, "add_worker_job_leases.sql"));
        await ExecuteAsync("CREATE SCHEMA legacy; SET search_path TO legacy, public;");
        await ExecuteAsync(schema);
        await ExecuteAsync("""
            INSERT INTO worker_job_executions(job_id, source_event_id, consumer_group, source_stream_id, job_type,
                status, consumer_name, started_at, heartbeat_at, completed_at)
            VALUES (gen_random_uuid(), gen_random_uuid(), 'notification', '1-0', 'TreePurged',
                    'SUCCEEDED', 'old', now(), now(), now()),
                   (gen_random_uuid(), gen_random_uuid(), 'trash', '2-0', 'TrashOperationRequested',
                    'PROCESSING', 'old', now(), now(), NULL)
            """);
        Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(upgrade));
        await ExecuteAsync("ROLLBACK; DELETE FROM worker_job_executions WHERE status = 'PROCESSING';");
        await ExecuteAsync(upgrade);
        await using var check = new NpgsqlCommand("""
            SELECT count(*) FROM worker_job_executions
             WHERE status = 'SUCCEEDED' AND lease_expires_at IS NULL
               AND to_regclass('legacy."IX_worker_job_executions_status_heartbeat_at_id"') IS NULL
               AND to_regclass('legacy."IX_worker_job_executions_status_completed_at"') IS NOT NULL
            """, connection);
        Assert.That(await check.ExecuteScalarAsync(), Is.EqualTo(1));

        async Task ExecuteAsync(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }
    }
}
