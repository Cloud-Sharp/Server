using CloudSharp.Infrastructure.Persistence.DbContext;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NUnit.Framework;
using Testcontainers.PostgreSql;

namespace CloudSharp.Infrastructure.Tests.Persistence.Configurations;

[TestFixture]
public sealed class EventConsumerConfigurationTests
{
    [Test]
    public async Task UpgradeScript_ShouldInstallConsumerTablesAndRejectDuplicateJobs()
    {
        await using var postgres = new PostgreSqlBuilder().WithImage("postgres:17-alpine").Build();
        await postgres.StartAsync();
        await using var db = new NpgsqlConnection(postgres.GetConnectionString());
        await db.OpenAsync();
        await using var prerequisite = new NpgsqlCommand("""
            CREATE TABLE users (id bigint PRIMARY KEY);
            CREATE TABLE spaces (id bigint PRIMARY KEY);
            INSERT INTO users VALUES (1);
            """, db);
        await prerequisite.ExecuteNonQueryAsync();
        var script = await File.ReadAllTextAsync(Path.Combine(TestContext.CurrentContext.TestDirectory,
            "add_event_consumers.sql"));
        await using var migrate = new NpgsqlCommand(script, db);
        await migrate.ExecuteNonQueryAsync();

        await using var insert = new NpgsqlCommand("""
            INSERT INTO notifications
              (public_id, recipient_user_id, source_event_id, type, payload_json, occurred_at, created_at)
            VALUES (gen_random_uuid(), 1, gen_random_uuid(), 'TREE_PURGED', '{}', now(), now());
            """, db);
        Assert.That(await insert.ExecuteNonQueryAsync(), Is.EqualTo(1));
        await using var job = new NpgsqlCommand("""
            INSERT INTO worker_job_executions
              (job_id, source_event_id, consumer_group, source_stream_id, job_type, consumer_name,
               started_at, heartbeat_at)
            SELECT gen_random_uuid(), source_event_id, 'notification', '1-0', 'TreePurged', 'worker', now(), now()
            FROM notifications;
            """, db);
        Assert.That(await job.ExecuteNonQueryAsync(), Is.EqualTo(1));
        var conflict = Assert.ThrowsAsync<PostgresException>(async () => await job.ExecuteNonQueryAsync());
        Assert.That(conflict!.SqlState, Is.EqualTo(PostgresErrorCodes.UniqueViolation));
    }

    [Test]
    public void GenerateCreateScript_ShouldEnforceRecipientAndJobIdempotency()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:PostgreSql"] = "Host=localhost;Database=cloudsharp;Username=cloudsharp",
        }).Build();
        using var provider = new ServiceCollection().AddPostgreSqlPersistence(configuration).BuildServiceProvider();
        using var scope = provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var sql = db.Database.GenerateCreateScript();
        Assert.That(sql, Does.Contain("CREATE TABLE notifications"));
        Assert.That(sql, Does.Contain("CREATE TABLE worker_job_executions"));
        Assert.That(sql, Does.Contain("ck_worker_job_executions_state"));
        Assert.That(sql, Does.Contain("CHECK ((status = 'PROCESSING') = (lease_expires_at IS NOT NULL))"));
        var workerJobIndexes = sql.Split('\n')
            .Where(line => line.Contains("INDEX") && line.Contains("ON worker_job_executions"))
            .ToArray();
        Assert.That(workerJobIndexes, Has.None.Contains("heartbeat_at"));
        Assert.That(workerJobIndexes, Has.None.Contains("lease_expires_at"));
        Assert.That(sql, Does.Contain("ON worker_job_executions (status, completed_at)"));
        Assert.That(sql, Does.Contain("ON notifications (recipient_user_id, source_event_id, type)"));
        Assert.That(sql, Does.Contain("ON worker_job_executions (source_event_id, consumer_group)"));
        Assert.That(sql, Does.Contain("ON worker_job_executions (failure_id) WHERE failure_id IS NOT NULL"));
        Assert.That(sql, Does.Contain("ON notifications (recipient_user_id, id DESC)"));
        Assert.That(sql, Does.Contain("ck_notifications_expiry"));
        Assert.That(sql, Does.Contain("CREATE TYPE worker_execution_status_t AS ENUM"));
    }
}
