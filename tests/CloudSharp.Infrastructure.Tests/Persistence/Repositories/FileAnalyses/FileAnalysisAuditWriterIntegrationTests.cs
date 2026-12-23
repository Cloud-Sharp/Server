using System.Text.Json;
using CloudSharp.Core.Abstractions.Persistence.FileAnalyses;
using CloudSharp.Core.Common.Actors;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.Domain.Users;
using CloudSharp.Infrastructure.Tests.Persistence.Repositories.Trash;
using Dapper;
using FluentResults;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;
using static CloudSharp.Infrastructure.Tests.Persistence.Repositories.FolderRepositoryAssertions;
using static CloudSharp.Infrastructure.Tests.Persistence.Repositories.FolderRepositoryTestDatabase;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.FileAnalyses;

/// <summary>RP-106·107 IFileAnalysisAuditWriter의 PostgreSQL 계약이다.</summary>
[TestFixture]
[Category("Integration")]
[NonParallelizable]
public sealed class FileAnalysisAuditWriterIntegrationTests
{
    private static readonly CurrentActor Actor =
        CurrentActor.ForSession(UserId, Guid.CreateVersion7(), SystemRole.User, Guid.CreateVersion7());

    private readonly FolderRepositoryTestDatabase database = new("cloudsharp_analysis_audit_writer");

    [OneTimeSetUp]
    public Task StartAsync() => database.StartAsync();

    [SetUp]
    public async Task ResetAsync()
    {
        await database.ResetAsync();
        await using var sql = await database.OpenConnectionAsync();
        await sql.ExecuteAsync("TRUNCATE TABLE audit_events RESTART IDENTITY");
    }

    [OneTimeTearDown]
    public async Task StopAsync() => await database.DisposeAsync();

    [TestCase(null)]
    [TestCase("운영자가 확인한 재시도")]
    [Property("CaseId", "RP-106-DB-01")]
    public async Task RecordRetryAsync_ShouldStageOneUserAuditWithoutQuerying(string? reason)
    {
        var audit = RetryAudit(reason);
        var before = DateTimeOffset.UtcNow;

        var row = await RecordAsync((writer, ct) => writer.RecordRetryAsync(audit, ct));

        Assert.Multiple(() =>
        {
            Assert.That(row.EventType, Is.EqualTo("FILE_ANALYSIS_RETRY_REQUESTED"));
            Assert.That((row.ActorType, row.ActorUserId, row.ActorPublicId),
                Is.EqualTo(("USER", (long?)UserId, (Guid?)Actor.UserPublicId)));
        });
        AssertCommon(row, audit.FilePublicId, audit.SpacePublicId, before);
        AssertMetadata(row, new Dictionary<string, string?>
        {
            ["mountPublicId"] = audit.MountPublicId.ToString(),
            ["previousAnalysisPublicId"] = audit.PreviousAnalysisPublicId.ToString(),
            ["newAnalysisPublicId"] = audit.NewAnalysisPublicId.ToString(),
            ["analysisType"] = "MALWARE_SCAN",
            ["reason"] = reason,
        });
    }

    [Test]
    [Property("CaseId", "RP-107-DB-01")]
    public async Task RecordMalwareDetectionAsync_ShouldStageOneSystemAuditWithoutQuerying()
    {
        var audit = DetectionAudit();
        var before = DateTimeOffset.UtcNow;

        var row = await RecordAsync((writer, ct) => writer.RecordMalwareDetectionAsync(audit, ct));

        Assert.Multiple(() =>
        {
            Assert.That(row.EventType, Is.EqualTo("FILE_MALWARE_DETECTED"));
            Assert.That((row.ActorType, row.ActorUserId, row.ActorPublicId),
                Is.EqualTo(("SYSTEM", null as long?, null as Guid?)));
        });
        AssertCommon(row, audit.FilePublicId, audit.SpacePublicId, before);
        AssertMetadata(row, new Dictionary<string, string?>
        {
            ["mountPublicId"] = audit.MountPublicId.ToString(),
            ["analysisPublicId"] = audit.AnalysisPublicId.ToString(),
        });
    }

    [Test]
    [Property("CaseId", "RP-106-DB-02")]
    public async Task Record_ShouldRequireAnActiveTransaction()
    {
        await using var scope = database.CreateScope();

        Assert.ThrowsAsync<InvalidOperationException>(() => scope.AnalysisAudit.RecordRetryAsync(RetryAudit(null)));
        Assert.ThrowsAsync<InvalidOperationException>(
            () => scope.AnalysisAudit.RecordMalwareDetectionAsync(DetectionAudit()));
        Assert.That(scope.Context.ChangeTracker.HasChanges(), Is.False);
        Assert.That(await scope.Context.AuditEvents.CountAsync(), Is.Zero);
    }

    [Test]
    [Property("CaseId", "RP-106-DB-03")]
    public async Task Record_ShouldLeaveNothingWhenTheCallerRollsBackOrDoesNotSave()
    {
        await using var scope = database.CreateScope();
        foreach (var save in new[] { true, false })
        {
            var result = await scope.Executor.ExecuteAsync(async ct =>
            {
                AssertSuccess(await scope.AnalysisAudit.RecordRetryAsync(RetryAudit(null), ct));
                AssertSuccess(await scope.AnalysisAudit.RecordMalwareDetectionAsync(DetectionAudit(), ct));
                if (!save) return Result.Ok();
                AssertSuccess(await scope.UnitOfWork.SaveChangesAsync(ct));
                return Result.Fail("abort");
            });

            Assert.That(result.IsSuccess, Is.EqualTo(!save));
            Assert.That(await scope.Context.AuditEvents.CountAsync(), Is.Zero);
        }
    }

    [Test]
    [Property("CaseId", "RP-106-DB-04")]
    public async Task RecordRetryAsync_ShouldRejectANonSessionActor()
    {
        var actor = CurrentActor.ForMcp(UserId, Guid.CreateVersion7(), SystemRole.User, 5, Guid.CreateVersion7());
        await using var scope = database.CreateScope();
        await using var transaction = await scope.Context.Database.BeginTransactionAsync();

        Assert.ThrowsAsync<ArgumentException>(
            () => scope.AnalysisAudit.RecordRetryAsync(RetryAudit(null) with { Actor = actor }));

        Assert.That(scope.Context.ChangeTracker.HasChanges(), Is.False);
    }

    private async Task<AuditEventRow> RecordAsync(
        Func<IFileAnalysisAuditWriter, CancellationToken, Task<Result>> record)
    {
        await using var scope = database.CreateScope();
        AssertSuccess(await scope.Executor.ExecuteAsync(async ct =>
        {
            using (var recorder = new NpgsqlCommandRecorder())
            {
                AssertSuccess(await record(scope.AnalysisAudit, ct));
                Assert.That(recorder.CommandCount, Is.Zero, "Registration must not send any SQL.");
            }

            AssertSuccess(await scope.UnitOfWork.SaveChangesAsync(ct));
            return Result.Ok();
        }));
        await using var sql = await database.OpenConnectionAsync();
        Assert.That(await sql.ExecuteScalarAsync<int>("SELECT count(*)::int FROM outbox_events"), Is.Zero);
        return (await TrashRepositoryTestData.ReadAuditRowsAsync(sql)).Single();
    }

    private static void AssertCommon(AuditEventRow row, Guid filePublicId, Guid spacePublicId, DateTimeOffset before) =>
        Assert.Multiple(() =>
        {
            Assert.That(row.EventId.Version, Is.EqualTo(7));
            Assert.That(row.SourceEventId, Is.Null);
            Assert.That((row.SubjectType, row.SubjectPublicId), Is.EqualTo(("FILE", (Guid?)filePublicId)));
            Assert.That((row.SpaceId, row.SpacePublicId), Is.EqualTo(((long?)SpaceId, (Guid?)spacePublicId)));
            Assert.That((row.Outcome, row.ReasonCode), Is.EqualTo(("SUCCESS", null as string)));
            Assert.That(row.OccurredAt, Is.EqualTo(UpdatedAt));
            // PostgreSQL은 마이크로초까지 저장한다.
            Assert.That(row.CreatedAt, Is.InRange(before.AddMilliseconds(-1), DateTimeOffset.UtcNow.AddMilliseconds(1)));
        });

    /// <summary>값이 null인 항목은 속성 자체가 없어야 한다.</summary>
    private static void AssertMetadata(AuditEventRow row, IReadOnlyDictionary<string, string?> expected)
    {
        using var json = JsonDocument.Parse(row.MetadataJson);
        Assert.That(json.RootElement.EnumerateObject().ToDictionary(property => property.Name, property => property.Value.GetString()),
            Is.EquivalentTo(expected.Where(pair => pair.Value is not null)));
    }

    private static FileAnalysisRetryAudit RetryAudit(string? reason) => new(
        Guid.CreateVersion7(), Guid.CreateVersion7(), FileAnalysisType.MalwareScan, Guid.CreateVersion7(),
        Guid.CreateVersion7(), SpaceId, Guid.CreateVersion7(), Actor, reason, UpdatedAt);

    private static FileMalwareDetectionAudit DetectionAudit() => new(
        Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), SpaceId, Guid.CreateVersion7(), UpdatedAt);
}
