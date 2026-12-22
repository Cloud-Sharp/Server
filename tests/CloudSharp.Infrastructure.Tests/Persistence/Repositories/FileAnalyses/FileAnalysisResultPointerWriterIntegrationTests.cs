using CloudSharp.Core.Abstractions.Persistence.FileAnalyses;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Infrastructure.Tests.Persistence.Repositories.Tags;
using Dapper;
using FluentResults;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NUnit.Framework;
using static CloudSharp.Infrastructure.Tests.Persistence.Repositories.FolderRepositoryAssertions;
using static CloudSharp.Infrastructure.Tests.Persistence.Repositories.FolderRepositoryTestDatabase;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.FileAnalyses;

/// <summary>RP-68 IFileAnalysisResultPointerWriter의 PostgreSQL 계약과, 같은 파일을 바꾸는 저장과의 잠금 순서다.</summary>
[TestFixture]
[Category("Integration")]
[NonParallelizable]
public sealed class FileAnalysisResultPointerWriterIntegrationTests
{
    private const string MetadataJson = """{"magikaGroup":"image","previewKind":"IMAGE"}""";
    private const string ThumbnailJson = """{"storageObjectKey":"derived/a.webp"}""";
    private readonly FolderRepositoryTestDatabase database = new("cloudsharp_analysis_pointer_writer");

    [OneTimeSetUp]
    public Task StartAsync() => database.StartAsync();

    [SetUp]
    public Task ResetAsync() => database.ResetAsync();

    [OneTimeTearDown]
    public async Task StopAsync() => await database.DisposeAsync();

    [Test]
    [Property("CaseId", "RP-68-DB-01")]
    public async Task TryAdvanceAsync_ShouldRequireATransactionAndAStoredResultWithAPointer()
    {
        var file = await database.InsertFileAsync(database.MountId, null, "a.png");
        var metadata = await SeedResultAsync(file, FileAnalysisType.Metadata, 1);
        var pending = await LoadAsync(await database.InsertFileAnalysisAsync(file.Id, FileAnalysisType.Thumbnail));
        var scan = await LoadAsync(await database.InsertFileAnalysisAsync(file.Id, FileAnalysisType.MalwareScan,
            FileAnalysisStatus.Completed, resultJson: """{"verdict":"PASSED"}""", completedAt: UpdatedAt));
        await using var scope = database.CreateScope();

        Assert.ThrowsAsync<InvalidOperationException>(() => scope.ResultPointers.TryAdvanceAsync(metadata));
        await using var transaction = await scope.Context.Database.BeginTransactionAsync();
        Assert.ThrowsAsync<ArgumentException>(() => scope.ResultPointers.TryAdvanceAsync(pending));
        Assert.ThrowsAsync<ArgumentException>(() => scope.ResultPointers.TryAdvanceAsync(scan));
        await transaction.RollbackAsync();
        Assert.That(await PointersAsync(file), Is.EqualTo((null as long?, null as long?)));
    }

    [Test]
    [Property("CaseId", "RP-68-DB-02")]
    public async Task TryAdvanceAsync_ShouldMoveOnlyToANewerResultAndKeepTheFileVersion()
    {
        var file = await database.InsertFileAsync(database.MountId, null, "a.png", version: 7);
        var first = await SeedResultAsync(file, FileAnalysisType.Metadata, 1);
        var second = await SeedResultAsync(file, FileAnalysisType.Metadata, 2, FileAnalysisStatus.Partial);
        var third = await SeedResultAsync(file, FileAnalysisType.Metadata, 3);

        Assert.That(await AdvanceAsync(second), Is.EqualTo(new FileAnalysisResultPointerUpdate(true, true)));
        Assert.That(await AdvanceAsync(first), Is.EqualTo(new FileAnalysisResultPointerUpdate(false, false)));
        Assert.That(await AdvanceAsync(second), Is.EqualTo(new FileAnalysisResultPointerUpdate(false, false)));
        Assert.That(await PointersAsync(file), Is.EqualTo(((long?)second.Id, null as long?)));
        Assert.That(await AdvanceAsync(third), Is.EqualTo(new FileAnalysisResultPointerUpdate(true, false)));

        var thumbnail = await SeedResultAsync(file, FileAnalysisType.Thumbnail, 1);
        Assert.That(await AdvanceAsync(thumbnail), Is.EqualTo(new FileAnalysisResultPointerUpdate(true, true)));
        Assert.That(await PointersAsync(file), Is.EqualTo(((long?)third.Id, (long?)thumbnail.Id)));

        await using var sql = await database.OpenConnectionAsync();
        var entry = await ReadEntryAsync(sql, file.Id);
        Assert.That(entry.Version, Is.EqualTo(7));
        Assert.That(entry.UpdatedAt, Is.EqualTo(UpdatedAt));
    }

    [Test]
    [Property("CaseId", "RP-68-DB-03")]
    public async Task TryAdvanceAsync_ShouldRollBackWithTheApplicationTransaction()
    {
        var file = await database.InsertFileAsync(database.MountId, null, "a.png");
        var metadata = await SeedResultAsync(file, FileAnalysisType.Metadata, 1);
        await using var scope = database.CreateScope();

        var applied = await scope.Executor.ExecuteAsync(async ct =>
        {
            Assert.That(RequireSuccess(await scope.ResultPointers.TryAdvanceAsync(metadata, ct)).Updated, Is.True);
            return Result.Fail("auto tag conflict");
        });

        Assert.That(applied.IsFailed, Is.True);
        Assert.That(await PointersAsync(file), Is.EqualTo((null as long?, null as long?)));
    }

    [Test]
    [Property("CaseId", "RP-68-DB-04")]
    public async Task TryAdvanceAsync_ShouldNotDeadlockWithAScanVerdictOnTheSameFile()
    {
        var file = await database.InsertFileAsync(database.MountId, null, "a.png");
        var metadata = await SeedResultAsync(file, FileAnalysisType.Metadata, 1);
        var now = UpdatedAt.AddMinutes(1);
        await using var observer = await database.OpenConnectionAsync();
        await using var tagging = database.CreateScope();
        await using var verdict = database.CreateScope();
        var tagged = RequireSuccess(await tagging.FileAccess.FindByIdAsync(file.Id))!.File;
        var scanned = RequireSuccess(await verdict.FileAccess.FindByIdAsync(file.Id))!.File;
        AssertSuccess(tagged.MarkTagsChanged(now));
        AssertSuccess(scanned.MarkScanPassed(now));

        // 자동 태그가 새 Tag를 만들 때처럼, 포인터를 옮긴 뒤 파일 버전을 올리기 전에 검사 판정이 끼어든다.
        await using var transaction = await tagging.Context.Database.BeginTransactionAsync();
        var holderPid = await tagging.GetBackendPidAsync();
        Assert.That(RequireSuccess(await tagging.ResultPointers.TryAdvanceAsync(metadata)).Updated, Is.True);
        await using var waiter = await TagRepositoryLocking.StartWaiterAsync(verdict, async ct =>
        {
            AssertSuccess(await verdict.FileWriter.UpdateAsync(scanned, expectedVersion: 1, ct));
            return await verdict.UnitOfWork.SaveChangesAsync(ct);
        });
        await TagRepositoryLocking.WaitUntilBlockedByAsync(observer, waiter, holderPid);

        AssertSuccess(await tagging.FileWriter.UpdateAsync(tagged, expectedVersion: 1));
        RequireSuccess(await tagging.UnitOfWork.SaveChangesAsync().WaitAsync(FolderRepositoryTestDatabase.Timeout));
        await transaction.CommitAsync();

        AssertErrorCode(await waiter.Call.WaitAsync(FolderRepositoryTestDatabase.Timeout),
            ErrorCodes.Common.PreconditionFailed);
        await waiter.RollbackAsync();
        Assert.That(await PointersAsync(file), Is.EqualTo(((long?)metadata.Id, null as long?)));
    }

    [Test]
    [Property("CaseId", "RP-67-DB-02")]
    public async Task ReadUnplannedFileForUpdateAsync_ShouldNotHoldTheFileRowWhileWaitingForItsEntry()
    {
        var file = await database.InsertFileAsync(database.MountId, null, "a.png");
        await using var holder = await database.OpenConnectionAsync();
        await using var held = await holder.BeginTransactionAsync();
        await holder.ExecuteAsync(
            "SELECT 1 FROM directory_entries WHERE id = @Id FOR NO KEY UPDATE", new { file.Id }, held);
        await using var scope = database.CreateScope();
        await using var waiter = await TagRepositoryLocking.StartWaiterAsync(
            scope, ct => scope.AnalysisMaintenance.ReadUnplannedFileForUpdateAsync(file.PublicId!.Value, ct));
        await using var observer = await database.OpenConnectionAsync();
        await TagRepositoryLocking.WaitUntilBlockedByAsync(observer, waiter, holder.ProcessID);

        var lockedByWaiter = await IsFileRowLockedAsync(observer, file);
        await held.CommitAsync();
        var unplanned = RequireSuccess(await waiter.Call.WaitAsync(FolderRepositoryTestDatabase.Timeout));

        // 파일을 바꾸는 저장은 항목 행 다음에 files 행을 잠근다. 대기자가 files를 쥐고 있으면 서로 기다린다.
        Assert.That(lockedByWaiter, Is.False);
        Assert.That(unplanned, Is.EqualTo(file.PublicId));
    }

    private static async Task<bool> IsFileRowLockedAsync(NpgsqlConnection sql, SeededEntry file)
    {
        try
        {
            await sql.ExecuteAsync("SELECT id FROM files WHERE id = @Id FOR NO KEY UPDATE NOWAIT", new { file.Id });
            return false;
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.LockNotAvailable)
        {
            return true;
        }
    }

    private async Task<FileAnalysis> SeedResultAsync(
        SeededEntry file, FileAnalysisType type, int sequence, FileAnalysisStatus status = FileAnalysisStatus.Completed) =>
        await LoadAsync(await database.InsertFileAnalysisAsync(file.Id, type, status, executionSequence: sequence,
            resultJson: type == FileAnalysisType.Metadata ? MetadataJson : ThumbnailJson,
            errorCode: status == FileAnalysisStatus.Partial ? "PARTIAL_WARNING" : null,
            attempt: 1, startedAt: UpdatedAt, completedAt: UpdatedAt));

    private async Task<FileAnalysis> LoadAsync(long id)
    {
        await using var scope = database.CreateScope();
        return RequireSuccess(await scope.AnalysisReader.FindByIdAsync(id))!;
    }

    private async Task<FileAnalysisResultPointerUpdate> AdvanceAsync(FileAnalysis analysis)
    {
        await using var scope = database.CreateScope();
        return RequireSuccess(await scope.Executor.ExecuteAsync(ct => scope.ResultPointers.TryAdvanceAsync(analysis, ct)));
    }

    private async Task<(long? Metadata, long? Thumbnail)> PointersAsync(SeededEntry file)
    {
        await using var sql = await database.OpenConnectionAsync();
        return await sql.QuerySingleAsync<(long?, long?)>(
            "SELECT latest_metadata_analysis_id, latest_thumbnail_analysis_id FROM files WHERE id = @Id", new { file.Id });
    }
}
