using CloudSharp.Core.Domain.Workers;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NUnit.Framework;
using Testcontainers.PostgreSql;

namespace CloudSharp.Infrastructure.Tests.Persistence.Entities;

[TestFixture]
public sealed class WorkerJobExecutionEntityTests
{
    private static readonly DateTimeOffset StartedAt = new(2026, 12, 21, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset HeartbeatAt = StartedAt.AddSeconds(70);

    [TestCase(JobExecutionStatus.Processing, WorkerExecutionStatus.Processing)]
    [TestCase(JobExecutionStatus.Succeeded, WorkerExecutionStatus.Succeeded)]
    [TestCase(JobExecutionStatus.Failed, WorkerExecutionStatus.Failed)]
    [TestCase(JobExecutionStatus.Dead, WorkerExecutionStatus.Dead)]
    public void FromDomain_ShouldRoundTripExecution(JobExecutionStatus status, WorkerExecutionStatus storedStatus)
    {
        var execution = Execution(status, id: 37);

        var entity = WorkerJobExecutionEntity.FromDomain(execution);
        var restored = entity.ToDomain();

        Assert.Multiple(() =>
        {
            Assert.That(entity.Status, Is.EqualTo(storedStatus));
            Assert.That(entity.SourceStreamId, Is.EqualTo(execution.Delivery.SourceMessageId));
            Assert.That(restored, Is.Not.SameAs(execution));
            Assert.That(restored, Is.EqualTo(execution).UsingPropertiesComparer());
        });
    }

    [Test]
    public void UpdateFrom_ShouldKeepEntityIdAndClearOptionalValues()
    {
        var entity = WorkerJobExecutionEntity.FromDomain(Execution(JobExecutionStatus.Dead));
        Assert.That(entity.Id, Is.Zero);
        entity.Id = 37;

        var processing = Execution(JobExecutionStatus.Processing);
        entity.UpdateFrom(processing);

        Assert.Multiple(() =>
        {
            Assert.That(entity.Id, Is.EqualTo(37));
            Assert.That(entity.ToDomain().Delivery, Is.EqualTo(processing.Delivery));
            Assert.That(entity.LeaseExpiresAt, Is.EqualTo(processing.LeaseExpiresAt));
            Assert.That(entity.CompletedAt, Is.Null);
            Assert.That(entity.FailureId, Is.Null);
            Assert.That(entity.LastErrorCode, Is.Null);
            Assert.That(entity.DlqMessageId, Is.Null);
        });

        entity.UpdateFrom(Execution(JobExecutionStatus.Succeeded));
        Assert.That(entity.LeaseExpiresAt, Is.Null);
        Assert.That(entity.ResultJson, Is.Not.Null);
        entity.UpdateFrom(Execution(JobExecutionStatus.Failed));
        Assert.That(entity.ResultJson, Is.Null);
    }

    [Test]
    public void ToDomain_ShouldRejectInvalidStoredState()
    {
        var entity = WorkerJobExecutionEntity.FromDomain(Execution(JobExecutionStatus.Processing));
        entity.LeaseExpiresAt = null;
        Assert.Throws<ArgumentException>(() => entity.ToDomain());

        entity.Status = (WorkerExecutionStatus)99;
        Assert.Throws<InvalidOperationException>(() => entity.ToDomain());
    }

    [Test]
    [Category("Integration")]
    public async Task SaveChangesAsync_ShouldRequireLeaseExpiryOnlyForProcessing()
    {
        await using var postgres = new PostgreSqlBuilder().WithImage("postgres:17-alpine").Build();
        await postgres.StartAsync();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:PostgreSql"] = postgres.GetConnectionString(),
        }).Build();
        await using var provider = new ServiceCollection().AddPostgreSqlPersistence(configuration).BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.EnsureCreatedAsync();

        foreach (var status in Enum.GetValues<JobExecutionStatus>())
        {
            var execution = Execution(status);
            var entity = WorkerJobExecutionEntity.FromDomain(execution);
            entity.LeaseExpiresAt = status == JobExecutionStatus.Processing ? null : HeartbeatAt.AddMinutes(1);
            db.WorkerJobExecutions.Add(entity);
            var error = Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            Assert.That(error!.InnerException, Is.TypeOf<PostgresException>()
                .With.Property(nameof(PostgresException.SqlState)).EqualTo(PostgresErrorCodes.CheckViolation)
                .And.Property(nameof(PostgresException.ConstraintName)).EqualTo("ck_worker_job_executions_lease"));

            entity.LeaseExpiresAt = execution.LeaseExpiresAt;
            await db.SaveChangesAsync();
            var stored = (await db.WorkerJobExecutions.AsNoTracking().SingleAsync(j => j.Id == entity.Id)).ToDomain();
            Assert.That(stored.Status, Is.EqualTo(status));
            Assert.That(stored.LeaseExpiresAt, Is.EqualTo(execution.LeaseExpiresAt));
        }
    }

    private static WorkerJobExecution Execution(JobExecutionStatus status, long id = 0)
    {
        var delivery = new JobDelivery(new JobExecutionKey(Guid.CreateVersion7(), "trash"),
            "1797379260000-0", "trash-w2", "TrashOperationRequested", 2);
        var processing = status == JobExecutionStatus.Processing;
        var failed = status is JobExecutionStatus.Failed or JobExecutionStatus.Dead;
        return WorkerJobExecution.Reconstitute(id, Guid.CreateVersion7(), delivery, status, 2, StartedAt, HeartbeatAt,
            leaseExpiresAt: processing ? HeartbeatAt.AddMinutes(1) : null,
            completedAt: processing ? null : HeartbeatAt.AddSeconds(5),
            resultJson: status == JobExecutionStatus.Succeeded ? """{"count": 3}""" : null,
            failureId: failed ? Guid.CreateVersion7() : null,
            lastErrorCode: failed ? "JOB_PROCESSING_FAILED" : null,
            dlqMessageId: status == JobExecutionStatus.Dead ? "1797379265000-0" : null);
    }
}
