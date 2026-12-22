using CloudSharp.Infrastructure.Persistence.DbContext;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Configurations;

[TestFixture]
public sealed class EventConsumerConfigurationTests
{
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
