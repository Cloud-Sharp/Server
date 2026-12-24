using System.Text.Json;
using CloudSharp.Core.Abstractions.Persistence.FileAnalyses;
using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Common.Actors;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.Domain.Users;
using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.Tests.TestSupport.Builders;
using CloudSharp.Core.UseCases.FileAnalyses;
using CloudSharp.Core.UseCases.FileAnalyses.AdminRetries;
using CloudSharp.Core.UseCases.FileAnalyses.Retries;
using CloudSharp.Infrastructure.Tests.Persistence.Repositories.Trash;
using CloudSharp.TestSupport.Fakes;
using Dapper;
using FluentResults;
using Npgsql;
using NUnit.Framework;
using static CloudSharp.Infrastructure.Tests.Persistence.Repositories.FolderRepositoryAssertions;
using static CloudSharp.Infrastructure.Tests.Persistence.Repositories.FolderRepositoryTestDatabase;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.FileAnalyses;

/// <summary>
/// FA-06·08을 실제 저장소와 PostgreSQL에서 실행해 잠금 순서, 보관·삭제와의 경합, 감사와의 원자성을 확인한다.
/// </summary>
[TestFixture]
[Category("Integration")]
[NonParallelizable]
public sealed class FileAnalysisManualRetryIntegrationTests
{
    private const string Reason = "Operator approved another attempt.";
    private static readonly DateTimeOffset Now = UpdatedAt.AddHours(1);

    private static readonly CurrentActor User =
        CurrentActor.ForSession(UserId, Guid.CreateVersion7(), SystemRole.User, Guid.CreateVersion7());

    private static readonly CurrentActor Admin =
        CurrentActor.ForSession(OtherUserId, Guid.CreateVersion7(), SystemRole.SystemAdmin, Guid.CreateVersion7());

    private static readonly FileAnalysisWorkerSettings Settings = new(
        Enum.GetValues<FileAnalysisType>().ToDictionary(type => type,
            type => new FileAnalysisExecutorSettings(1, $"{type}-current", "v2", 3, TimeSpan.FromMinutes(2))),
        new FileAnalysisRetrySettings(TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(5), TimeSpan.Zero),
        new FileAnalysisMaintenanceSettings(TimeSpan.FromMinutes(1), TimeSpan.FromDays(1), 100), 2, 100);

    private readonly FolderRepositoryTestDatabase database = new("cloudsharp_analysis_manual_retry");
    private readonly LoseCommitAcknowledgementInterceptor loseAcknowledgement = new();
    private AuthorizedMountContext mount = null!;

    [OneTimeSetUp]
    public Task StartAsync() => database.StartAsync(loseAcknowledgement);

    [SetUp]
    public async Task ResetAsync()
    {
        await database.ResetAsync();
        database.Logs.Clear();
        // 인가 컨텍스트와 저장된 행이 같은 식별자를 갖게 한다.
        var snapshot = TestMountReadSnapshots.Mount(database.MountId, SpaceId);
        mount = TestMountReadSnapshots.MountContext(User, snapshot);
        await using var sql = await database.OpenConnectionAsync();
        await sql.ExecuteAsync("""
            TRUNCATE TABLE audit_events RESTART IDENTITY;
            UPDATE spaces SET public_id = @Space WHERE id = @SpaceId;
            UPDATE mounts SET public_id = @Mount WHERE id = @MountId;
            """, new { Space = mount.Space.SpacePublicId, SpaceId, Mount = mount.MountPublicId, database.MountId });
    }

    [OneTimeTearDown]
    public async Task StopAsync() => await database.DisposeAsync();

    [TestCase(false)]
    [TestCase(true)]
    [Property("CaseId", "FA-06-DB-01")]
    public async Task Retry_ShouldCommitExecutionOutboxAndAuditTogether(bool admin)
    {
        var target = await SeedAsync(FileAnalysisType.Metadata, sequence: 4);

        var created = RequireSuccess(await RetryAsync(admin, target));

        var rows = await ExecutionsAsync();
        Assert.That(rows.Select(row => (row.PublicId, row.Status, row.Sequence)), Is.EqualTo(new[]
        {
            (target.PublicId, "FAILED", 4), (created, "PENDING", 5),
        }));
        Assert.That((rows[1].Provider, rows[1].Attempt), Is.EqualTo(("Metadata-current", 0)));
        Assert.That(await PlannedAsync(), Is.EqualTo(new[] { created }));
        var audit = (await AuditsAsync()).Single();
        var actor = admin ? Admin : User;
        Assert.That((audit.EventType, audit.ActorType, audit.ActorUserId, audit.ActorPublicId),
            Is.EqualTo(("FILE_ANALYSIS_RETRY_REQUESTED", "USER", (long?)actor.UserId, (Guid?)actor.UserPublicId)));
        Assert.That((audit.SubjectPublicId, audit.SpaceId, audit.SpacePublicId),
            Is.EqualTo((target.File.PublicId, (long?)SpaceId, (Guid?)mount.Space.SpacePublicId)));
        Assert.That(audit.OccurredAt, Is.EqualTo(rows[1].CreatedAt));
        using var metadata = JsonDocument.Parse(audit.MetadataJson);
        Assert.That(metadata.RootElement.GetProperty("mountPublicId").GetGuid(), Is.EqualTo(mount.MountPublicId));
        Assert.That(metadata.RootElement.GetProperty("previousAnalysisPublicId").GetGuid(), Is.EqualTo(target.PublicId));
        Assert.That(metadata.RootElement.GetProperty("newAnalysisPublicId").GetGuid(), Is.EqualTo(created));
        Assert.That(metadata.RootElement.TryGetProperty("reason", out var reason) ? reason.GetString() : null,
            Is.EqualTo(admin ? Reason : null));

        // 분석 이력을 지워도 파일로 감사를 찾을 수 있다.
        await using var sql = await database.OpenConnectionAsync();
        await sql.ExecuteAsync("DELETE FROM file_analyses");
        Assert.That(await sql.ExecuteScalarAsync<int>(
            "SELECT count(*)::int FROM audit_events WHERE subject_type = 'FILE' AND subject_public_id = @PublicId",
            new { target.File.PublicId }), Is.EqualTo(1));
    }

    [TestCase(false)]
    [TestCase(true)]
    [Property("CaseId", "FA-06-DB-02")]
    public async Task Retry_ShouldRescanAfterARealVersionConflict(bool admin)
    {
        var target = await SeedAsync(FileAnalysisType.MalwareScan, version: 8);
        await using var scope = database.CreateScope();
        var writer = new ConflictingFileWriter(scope.FileWriter, conflicts: 1);

        var created = RequireSuccess(await RetryAsync(admin, target, scope, fileWriter: writer));

        Assert.That(writer.ExpectedVersions, Is.EqualTo(new long[] { 8, 8 }));
        Assert.That((await ExecutionsAsync()).Select(row => row.PublicId), Is.EqualTo(new[] { target.PublicId, created }));
        Assert.That(await PlannedAsync(), Is.EqualTo(new[] { created }));
        Assert.That(await AuditsAsync(), Has.Count.EqualTo(1));
        Assert.That(await FileAsync(target), Is.EqualTo(("PENDING", 9L)));
        Assert.That(AuditAlerts(), Is.Empty);
    }

    [TestCase(false)]
    [TestCase(true)]
    [Property("CaseId", "FA-06-DB-03")]
    public async Task Retry_ShouldReturnRequestConflictAfterTwoRealVersionConflicts(bool admin)
    {
        var target = await SeedAsync(FileAnalysisType.MalwareScan, version: 8);
        await using var scope = database.CreateScope();
        var writer = new ConflictingFileWriter(scope.FileWriter, conflicts: 2);

        var result = await RetryAsync(admin, target, scope, fileWriter: writer);

        AssertErrorCode(result, ErrorCodes.Common.RequestConflict);
        Assert.That(writer.ExpectedVersions, Has.Count.EqualTo(2));
        await AssertUnchangedAsync(target, "FAILED", 8);
        Assert.That(AuditAlerts(), Is.Empty);
    }

    [TestCase(false)]
    [TestCase(true)]
    [Property("CaseId", "FA-06-DB-04")]
    public async Task Retry_ShouldRollBackAndAlertWhenTheAuditCannotBeSaved(bool admin)
    {
        var target = await SeedAsync(FileAnalysisType.MalwareScan, version: 8);
        await using var sql = await database.OpenConnectionAsync();
        await sql.ExecuteAsync("""
            ALTER TABLE audit_events ADD CONSTRAINT tmp_reject_retry_audit CHECK (event_type <> 'FILE_ANALYSIS_RETRY_REQUESTED')
            """);
        try
        {
            var result = await RetryAsync(admin, target);

            Assert.That(result.IsFailed, Is.True);
            await AssertUnchangedAsync(target, "FAILED", 8);
            var alert = AuditAlerts().Single();
            Assert.That(alert, Does.StartWith("Error|"));
            Assert.That(alert, Does.Contain("rolled back"));
            Assert.That(alert, Does.Contain("Retry").And.Contain(target.File.PublicId.ToString()));
            Assert.That(alert, Does.Not.Contain(Reason));
        }
        finally
        {
            await sql.ExecuteAsync("ALTER TABLE audit_events DROP CONSTRAINT tmp_reject_retry_audit");
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    [Property("CaseId", "FA-06-DB-10")]
    public async Task Retry_ShouldReportUnknownOutcomeWhenTheCommitResponseIsLost(bool admin)
    {
        var target = await SeedAsync(FileAnalysisType.MalwareScan, version: 8);
        loseAcknowledgement.Arm();

        var result = await RetryAsync(admin, target);

        AssertErrorCode(result, ErrorCodes.Common.DependencyUnavailable);
        var created = (await ExecutionsAsync()).Single(row => row.Status == "PENDING").PublicId;
        Assert.That(await FileAsync(target), Is.EqualTo(("PENDING", 9L)));
        Assert.That(await PlannedAsync(), Is.EqualTo(new[] { created }));
        var audit = (await AuditsAsync()).Single();
        using var metadata = JsonDocument.Parse(audit.MetadataJson);
        Assert.That(metadata.RootElement.GetProperty("newAnalysisPublicId").GetGuid(), Is.EqualTo(created));
        var alert = AuditAlerts().Single();
        Assert.That(alert, Does.Contain("commit outcome is unknown").And.Contain(created.ToString()));
        Assert.That(alert, Does.Not.Contain("rolled back").And.Not.Contain(Reason));
    }

    [TestCase(false, "MOUNT_ARCHIVED", ErrorCodes.Mount.Archived)]
    [TestCase(false, "ARCHIVED", ErrorCodes.Space.Archived)]
    [TestCase(false, "DELETING", ErrorCodes.Common.ResourceNotFound)]
    [TestCase(false, "DELETED", ErrorCodes.Common.ResourceNotFound)]
    [TestCase(false, "PURGING", ErrorCodes.Common.ResourceNotFound)]
    [TestCase(false, "PURGED", ErrorCodes.Common.ResourceNotFound)]
    [TestCase(true, "DELETING", ErrorCodes.FileAnalysis.InvalidState)]
    [TestCase(true, "DELETED", ErrorCodes.FileAnalysis.InvalidState)]
    [TestCase(true, "PURGING", ErrorCodes.Common.ResourceNotFound)]
    [TestCase(true, "PURGED", ErrorCodes.Common.ResourceNotFound)]
    [Property("CaseId", "FA-06-DB-05")]
    public async Task Retry_ShouldApplyStateCommittedWhileItWaitedForTheLock(bool admin, string change, string expected)
    {
        var target = await SeedAsync(FileAnalysisType.Metadata);

        var result = await RetryBehindAsync(admin, target, change);

        AssertErrorCode(result, expected);
        Assert.That(await ExecutionsAsync(), Has.Length.EqualTo(1));
        Assert.That(await PlannedAsync(), Is.Empty);
        Assert.That(await AuditsAsync(), Is.Empty);
    }

    [TestCase(false, "TRASHED")]
    [TestCase(true, "TRASHED")]
    [TestCase(true, "ARCHIVED")]
    [Property("CaseId", "FA-06-DB-06")]
    public async Task Retry_ShouldSucceedAfterWaitingForAPermittedChange(bool admin, string change)
    {
        var target = await SeedAsync(FileAnalysisType.Metadata);

        RequireSuccess(await RetryBehindAsync(admin, target, change));

        Assert.That(await PlannedAsync(), Has.Length.EqualTo(1));
        Assert.That(await AuditsAsync(), Has.Count.EqualTo(1));
    }

    [Test]
    [Property("CaseId", "FA-08-DB-01")]
    public async Task AdminRetry_ShouldNotWaitForAMountBeingArchived()
    {
        var target = await SeedAsync(FileAnalysisType.Metadata);
        await using var archiver = await database.OpenConnectionAsync();
        await using var transaction = await archiver.BeginTransactionAsync();
        await ChangeAsync(archiver, target, "MOUNT_ARCHIVED", transaction);

        RequireSuccess(await RetryAsync(admin: true, target).WaitAsync(FolderRepositoryTestDatabase.Timeout));

        await transaction.CommitAsync();
        Assert.That(await PlannedAsync(), Has.Length.EqualTo(1));
    }

    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    [Property("CaseId", "RP-39-DB-08")]
    public async Task Retry_ShouldHoldItsLocksUntilTheTransactionEnds(bool admin, bool rollBack)
    {
        var target = await SeedAsync(FileAnalysisType.Metadata);
        await using var scope = database.CreateScope();
        var held = new HeldAuditWriter(scope.AnalysisAudit, rollBack);
        var retry = RetryAsync(admin, target, scope, held);
        await held.Reached.WaitAsync(FolderRepositoryTestDatabase.Timeout);
        await using var observer = await database.OpenConnectionAsync();

        Assert.That(await UnlockedRowsAsync(observer, target), Is.EqualTo((false, false, admin)));

        // 재시도가 먼저 잠갔으므로 보관은 재시도가 끝날 때까지 기다린다. FA-08은 Mount를 잠그지 않아 Space로 확인한다.
        await using var archiver = await database.OpenConnectionAsync();
        var archiving = ChangeAsync(archiver, target, admin ? "ARCHIVED" : "MOUNT_ARCHIVED");
        await FileAnalysisRetryRaces.WaitUntilBlockedAsync(observer, archiver.ProcessID, archiving);
        held.Release();
        var result = await retry.WaitAsync(FolderRepositoryTestDatabase.Timeout);
        await archiving.WaitAsync(FolderRepositoryTestDatabase.Timeout);

        Assert.That(result.IsSuccess, Is.EqualTo(!rollBack));
        Assert.That(await UnlockedRowsAsync(observer, target), Is.EqualTo((true, true, true)));
        Assert.That(await ExecutionsAsync(), Has.Length.EqualTo(rollBack ? 1 : 2));
        Assert.That(await PlannedAsync(), Has.Length.EqualTo(rollBack ? 0 : 1));
        Assert.That(await AuditsAsync(), Has.Count.EqualTo(rollBack ? 0 : 1));
    }

    [TestCase(false)]
    [TestCase(true)]
    [Property("CaseId", "FA-06-DB-07")]
    public async Task ConcurrentRetries_ShouldLetOnlyTheFirstLockHolderSucceed(bool adminFirst)
    {
        var target = await SeedAsync(FileAnalysisType.MalwareScan, version: 8);
        await using var scope = database.CreateScope();
        var held = new HeldAuditWriter(scope.AnalysisAudit);
        var first = RetryAsync(adminFirst, target, scope, held);
        await held.Reached.WaitAsync(FolderRepositoryTestDatabase.Timeout);
        await using var observer = await database.OpenConnectionAsync();
        var holderPid = await scope.GetBackendPidAsync();

        var second = RetryAsync(!adminFirst, target);
        await FileAnalysisRetryRaces.WaitUntilBlockingAsync(observer, holderPid, second);
        held.Release();

        var created = RequireSuccess(await first.WaitAsync(FolderRepositoryTestDatabase.Timeout));
        AssertErrorCode(await second.WaitAsync(FolderRepositoryTestDatabase.Timeout), ErrorCodes.FileAnalysis.InvalidState);
        Assert.That((await ExecutionsAsync()).Select(row => row.PublicId), Is.EqualTo(new[] { target.PublicId, created }));
        Assert.That(await PlannedAsync(), Is.EqualTo(new[] { created }));
        Assert.That((await AuditsAsync()).Single().ActorUserId, Is.EqualTo((adminFirst ? Admin : User).UserId));
        Assert.That(await FileAsync(target), Is.EqualTo(("PENDING", 9L)));
    }

    [Test]
    [Property("CaseId", "FA-06-DB-08")]
    public async Task ConcurrentRetries_ShouldCreateExactlyOneExecutionWithoutDeadlock()
    {
        var target = await SeedAsync(FileAnalysisType.MalwareScan, version: 8);

        var results = await Task.WhenAll(Enumerable.Range(0, 12).Select(index => RetryAsync(index % 2 == 0, target)))
            .WaitAsync(FolderRepositoryTestDatabase.Timeout);

        Assert.That(results.Count(result => result.IsSuccess), Is.EqualTo(1));
        foreach (var rejected in results.Where(result => result.IsFailed))
            AssertErrorCode(rejected, ErrorCodes.FileAnalysis.InvalidState);
        Assert.That(await ExecutionsAsync(), Has.Length.EqualTo(2));
        Assert.That(await PlannedAsync(), Has.Length.EqualTo(1));
        Assert.That(await AuditsAsync(), Has.Count.EqualTo(1));
        Assert.That(AuditAlerts(), Is.Empty);
    }

    [Test]
    [Property("CaseId", "FA-06-DB-09")]
    public async Task UserRetry_ShouldNotFindAnExecutionOfAnotherMount()
    {
        var target = await SeedAsync(FileAnalysisType.Metadata, mountId: database.OtherMountId);

        AssertErrorCode(await RetryAsync(admin: false, target), ErrorCodes.Common.ResourceNotFound);
        RequireSuccess(await RetryAsync(admin: true, target));
    }

    private sealed record Target(SeededEntry File, Guid PublicId);

    private sealed record Execution(
        Guid PublicId, string Status, int Sequence, string? Provider, int Attempt, DateTimeOffset CreatedAt);

    private async Task<Target> SeedAsync(FileAnalysisType type, int sequence = 1, long version = 1, long? mountId = null)
    {
        var file = await database.InsertFileAsync(
            mountId ?? database.MountId, null, "a.png", version: version, scanStatus: FileScanStatus.Failed);
        var publicId = Guid.CreateVersion7();
        await database.InsertFileAnalysisAsync(file.Id, type, FileAnalysisStatus.Failed, executionSequence: sequence,
            errorCode: "ANALYSIS_PROVIDER_FAILED", attempt: 3, startedAt: CreatedAt, completedAt: UpdatedAt, publicId: publicId);
        return new Target(file, publicId);
    }

    private async Task<Result<Guid>> RetryAsync(bool admin, Target target)
    {
        await using var scope = database.CreateScope();
        return await RetryAsync(admin, target, scope);
    }

    private async Task<Result<Guid>> RetryAsync(
        bool admin, Target target, FolderRepositoryScope scope,
        IFileAnalysisAuditWriter? auditWriter = null, IFileWriter? fileWriter = null)
    {
        var (audit, files, clock) = (auditWriter ?? scope.AnalysisAudit, fileWriter ?? scope.FileWriter, new FakeClock(Now));
        if (admin)
        {
            var result = await new RetryAdminFileAnalysisUseCase(
                    scope.AnalysisReader, scope.FileAccess, new EnabledScanPolicy(), scope.AnalysisWriter, files, audit,
                    scope.AnalysisAuditAlerts, scope.UnitOfWork, scope.Executor, clock, Settings)
                .ExecuteAsync(new RetryAdminFileAnalysisCommand(new AuthorizedAdminContext(Admin), target.PublicId, Reason));
            return result.IsFailed ? Result.Fail<Guid>(result.Errors) : Result.Ok(result.Value.AnalysisPublicId);
        }
        else
        {
            var result = await new RetryFileAnalysisUseCase(
                    scope.TreeLock, scope.AnalysisReader, scope.FileAccess, new EnabledScanPolicy(), scope.AnalysisWriter,
                    files, audit, scope.AnalysisAuditAlerts, scope.UnitOfWork, scope.Executor, clock, Settings)
                .ExecuteAsync(new RetryFileAnalysisCommand(mount, target.PublicId));
            return result.IsFailed ? Result.Fail<Guid>(result.Errors) : Result.Ok(result.Value.AnalysisPublicId);
        }
    }

    /// <summary>변경을 먼저 실행하되 커밋하지 않은 채 재시도를 시작하고, 재시도가 기다리는 것을 본 뒤 커밋한다.</summary>
    private async Task<Result<Guid>> RetryBehindAsync(bool admin, Target target, string change)
    {
        await using var writer = await database.OpenConnectionAsync();
        await using var transaction = await writer.BeginTransactionAsync();
        await ChangeAsync(writer, target, change, transaction);
        await using var observer = await database.OpenConnectionAsync();
        var retry = RetryAsync(admin, target);
        await FileAnalysisRetryRaces.WaitUntilBlockingAsync(observer, writer.ProcessID, retry);
        await transaction.CommitAsync();
        return await retry.WaitAsync(FolderRepositoryTestDatabase.Timeout);
    }

    private Task<int> ChangeAsync(NpgsqlConnection sql, Target target, string change, NpgsqlTransaction? transaction = null) =>
        change switch
        {
            "MOUNT_ARCHIVED" => sql.ExecuteAsync(
                FileAnalysisRetryRaces.ArchiveMountSql, new { database.MountId, At = UpdatedAt }, transaction),
            "ARCHIVED" or "DELETING" or "DELETED" => sql.ExecuteAsync(
                FileAnalysisRetryRaces.SetSpaceStatusSql, new { SpaceId, Status = change, At = UpdatedAt }, transaction),
            "TRASHED" or "PURGING" or "PURGED" => sql.ExecuteAsync(
                FileAnalysisRetryRaces.SetFileStatusSql, new { FileId = target.File.Id, Status = change, At = UpdatedAt }, transaction),
            _ => throw new ArgumentOutOfRangeException(nameof(change), change, null),
        };

    /// <summary>다른 세션이 파일 항목, Space, Mount의 행을 각각 바로 잠글 수 있는지 본다.</summary>
    private async Task<(bool Entry, bool Space, bool Mount)> UnlockedRowsAsync(NpgsqlConnection sql, Target target)
    {
        async Task<bool> CanLockAsync(string table, long id) => (await sql.QueryAsync<long>(
            $"SELECT id FROM {table} WHERE id = @id FOR NO KEY UPDATE SKIP LOCKED", new { id })).Any();
        return (await CanLockAsync("directory_entries", target.File.Id), await CanLockAsync("spaces", SpaceId),
            await CanLockAsync("mounts", database.MountId));
    }

    private async Task AssertUnchangedAsync(Target target, string scanStatus, long version)
    {
        Assert.That((await ExecutionsAsync()).Select(row => row.PublicId), Is.EqualTo(new[] { target.PublicId }));
        Assert.That(await PlannedAsync(), Is.Empty);
        Assert.That(await AuditsAsync(), Is.Empty);
        Assert.That(await FileAsync(target), Is.EqualTo((scanStatus, version)));
    }

    private async Task<Execution[]> ExecutionsAsync()
    {
        await using var sql = await database.OpenConnectionAsync();
        return (await sql.QueryAsync("""
            SELECT public_id, status::text AS status, execution_sequence, provider, attempt, created_at
            FROM file_analyses ORDER BY execution_sequence
            """)).Select(row => new Execution(
                (Guid)row.public_id, (string)row.status, (int)row.execution_sequence, (string?)row.provider,
                (int)row.attempt, new DateTimeOffset((DateTime)row.created_at))).ToArray();
    }

    private async Task<Guid[]> PlannedAsync()
    {
        await using var sql = await database.OpenConnectionAsync();
        return (await sql.QueryAsync<Guid>(
            "SELECT aggregate_public_id FROM outbox_events WHERE event_type = 'FileAnalysisPlanned' ORDER BY id")).ToArray();
    }

    private async Task<IReadOnlyList<AuditEventRow>> AuditsAsync()
    {
        await using var sql = await database.OpenConnectionAsync();
        return await TrashRepositoryTestData.ReadAuditRowsAsync(sql);
    }

    private async Task<(string ScanStatus, long Version)> FileAsync(Target target)
    {
        await using var sql = await database.OpenConnectionAsync();
        return await sql.QuerySingleAsync<(string, long)>("""
            SELECT file.scan_status::text, entry.version FROM files file JOIN directory_entries entry ON entry.id = file.id
            WHERE file.id = @Id
            """, new { target.File.Id });
    }

    private string[] AuditAlerts() =>
        database.Logs.Messages.Where(message => message.Contains("FileAnalysisAuditAlerts", StringComparison.Ordinal)).ToArray();

    private sealed class EnabledScanPolicy : IMalwareScanPolicyReader
    {
        public Task<Result<MalwareScanPolicy>> ReadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Ok(new MalwareScanPolicy(true, MalwareResponseLevel.Warn)));
    }
}
