using System.Buffers.Text;
using System.Text.Json;
using CloudSharp.Core.Abstractions.Persistence.FileAnalyses;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Domain.Common.Event;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Infrastructure.Persistence.DbContext;
using FluentResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CloudSharp.Benchmarks.Sql.Scenarios.FileAnalysisPorts;

/// <summary>
/// 실패 목록 RP-104·105를 평소 Mount, 실행기 장애를 겪은 Mount, 재시도 이력이 쌓인 Mount와 전체 범위에서 측정한다.
/// 2026-12 검토에서 관리자용 부분 인덱스만 EF 모델에 넣었다. 기준선이 그 구성이고, 변형은 두 후보가 모두 없는 구성, Mount용만
/// 있는 구성, 둘 다 있는 구성이다. 쓰기 비용은 실행을 끝내는 갱신으로 잰다. 실패율과 이력 길이는
/// <c>--param failure_permille</c>와 <c>--param history</c>로 바꾼다. 기대 조건은 기본 매개변수의 값이다.
/// [File Analysis Repository](../../../../docs/repositories/file-analysis-repositories.md#실패-목록-rp-104105)
/// </summary>
internal sealed class FileAnalysisPortsScenario : SqlBenchScenario
{
    private const int PageSize = 50;

    private const string MountIndex = """
        CREATE INDEX idx_file_analyses_failed_mount ON file_analyses (mount_id, completed_at DESC, public_id DESC)
        WHERE status IN ('FAILED', 'PARTIAL');
        """;

    private const string AdminIndex = """
        CREATE INDEX idx_file_analyses_failed_admin ON file_analyses (completed_at DESC, public_id DESC)
        WHERE status IN ('FAILED', 'PARTIAL');
        """;

    private const string FinishFailedSql = """
        UPDATE file_analyses SET status = 'FAILED', error_code = 'ANALYSIS_PROVIDER_FAILED', completed_at = now()
        WHERE id IN (SELECT id FROM file_analyses WHERE status = 'PROCESSING' ORDER BY id LIMIT 1000)
        """;

    private const string FinishCompletedSql = """
        UPDATE file_analyses SET status = 'COMPLETED', result_json = jsonb_build_object('magikaGroup', 'code'), completed_at = now()
        WHERE id IN (SELECT id FROM file_analyses WHERE status = 'PROCESSING' ORDER BY id LIMIT 1000)
        """;

    private static readonly DateTimeOffset FirstAt = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public override string Name => "file-analysis-ports";

    public override string Description =>
        "Failed analysis listings RP-104/105 on 200k files with retry history, one Mount after an outage and one with "
        + "mostly superseded failures, plus the cost of finishing executions.";

    public override string SeedFile => "Scenarios/FileAnalysisPorts/seed.sql";

    public override IReadOnlyDictionary<string, string> DefaultParameters { get; } = new Dictionary<string, string>
    {
        ["files"] = "200000",
        ["failure_permille"] = "10",
        ["history"] = "5",
    };

    public override void Define(ScenarioBuilder builder, ScenarioParameters parameters)
    {
        var files = parameters.GetInt64("files");
        var middle = Cursor(files / 2);
        var deep = Cursor(files / 20);

        // RP-104. 첫 페이지와 가운데 페이지를 유형 필터 유무로 나눈다.
        Mount("rp-104-normal-first", "Mount 1, first page", 1).ExpectMaxSharedBuffers(5_000);
        Mount("rp-104-normal-middle", "Mount 1, page from the middle", 1, cursor: middle).ExpectMaxSharedBuffers(5_000);
        Mount("rp-104-normal-type-first", "Mount 1, THUMBNAIL, first page", 1, FileAnalysisType.Thumbnail);
        Mount("rp-104-normal-type-middle", "Mount 1, THUMBNAIL, page from the middle", 1, FileAnalysisType.Thumbnail, middle);
        Mount("rp-104-outage-first", "Mount 2 with 20% failures, first page", 2);
        Mount("rp-104-outage-middle", "Mount 2 with 20% failures, page from the middle", 2, cursor: middle);
        Mount("rp-104-history-first", "Mount 3 with mostly superseded failures, first page", 3);
        Mount("rp-104-history-type-first", "Mount 3, METADATA, first page", 3, FileAnalysisType.Metadata);
        Mount("rp-104-small-first", "Mount 4 with 2% of the files, first page", 4);

        // RP-105. 가장 오래된 쪽 페이지까지 본다. cursor가 행 값 비교라서 뒤쪽 페이지도 경계부터 읽는다.
        foreach (var page in new[]
        {
            Admin("rp-105-first", "first page"),
            Admin("rp-105-middle", "page from the middle", cursor: middle),
            Admin("rp-105-deep", "page near the oldest failure (95% skipped)", cursor: deep),
            Admin("rp-105-type-first", "THUMBNAIL, first page", FileAnalysisType.Thumbnail),
            Admin("rp-105-type-middle", "THUMBNAIL, page from the middle", FileAnalysisType.Thumbnail, middle),
        })
        {
            page.ExpectIndex("idx_file_analyses_failed_admin").ExpectNoSeqScan("file_analyses").ExpectMaxSharedBuffers(9_000);
        }

        // 실행을 끝내는 갱신. 상태가 다른 인덱스의 키라서 부분 인덱스가 없어도 HOT update가 아니다.
        builder.PortInRollbackTransaction("rp-100-finish-failed", "RP-100 UpdateAsync and save: one execution to FAILED",
            async (services, ct) =>
            {
                var analysis = Processing(files);
                analysis.Fail("ANALYSIS_PROVIDER_FAILED", FirstAt.AddYears(1)).ThrowIfFailed();
                (await services.GetRequiredService<IFileAnalysisWriter>().UpdateAsync(
                    analysis, FileAnalysisStatus.Processing, analysis.JobId, ct)).ThrowIfFailed();
                (await services.GetRequiredService<IUnitOfWork>().SaveChangesAsync(ct)).ThrowIfFailed();
            });
        Finish("finish-1000-failed", "1,000 executions from PROCESSING to FAILED", FinishFailedSql);
        Finish("finish-1000-completed", "1,000 executions from PROCESSING to COMPLETED", FinishCompletedSql);

        builder.Variant("no-failed-indexes", "drop the partial index for RP-105, the schema before the review",
            apply: "DROP INDEX idx_file_analyses_failed_admin;", revert: AdminIndex);
        builder.Variant("failed-mount-index", "replace it with the partial index for RP-104",
            apply: "DROP INDEX idx_file_analyses_failed_admin;" + MountIndex,
            revert: "DROP INDEX idx_file_analyses_failed_mount;" + AdminIndex);
        builder.Variant("failed-both-indexes", "keep it and add the partial index for RP-104",
            apply: MountIndex, revert: "DROP INDEX idx_file_analyses_failed_mount;");

        BenchCase Mount(string id, string title, long mountId, FileAnalysisType? type = null, string? cursor = null) =>
            builder.Port(id, $"RP-104 ReadMountPageAsync: {title}", (services, ct) =>
                services.GetRequiredService<IFailedFileAnalysisReader>().ReadMountPageAsync(mountId, type, cursor, PageSize, ct));

        BenchCase Admin(string id, string title, FileAnalysisType? type = null, string? cursor = null) =>
            builder.Port(id, $"RP-105 ReadAdminPageAsync: {title}", (services, ct) =>
                services.GetRequiredService<IFailedFileAnalysisReader>().ReadAdminPageAsync(type, cursor, PageSize, ct));

        void Finish(string id, string title, string sql) =>
            builder.PortInRollbackTransaction(id, title, (services, ct) =>
                services.GetRequiredService<AppDbContext>().Database.ExecuteSqlRawAsync(sql, ct));
    }

    /// <summary>마지막 파일의 처리 중인 METADATA 실행이다. 마지막 파일은 Mount 1에 있고 이력이 없다.</summary>
    private static FileAnalysis Processing(long file)
    {
        var id = file * 60 + 21;
        var done = FirstAt.AddSeconds(30 * file).AddSeconds(5).AddMinutes(1);
        return FileAnalysis.Reconstitute(
            id, AnalysisPublicId(id), 100_000_000 + file, 1, 1, FileAnalysisType.Metadata, FileAnalysisStatus.Processing,
            1, "executor", "v1", 1, Guid.Parse($"00000000-0000-7000-a000-{id:x12}"), null, null, 1,
            done.AddSeconds(-30), done.AddSeconds(-20), null,
            new ContentLocation(Guid.Parse("00000000-0000-7000-a000-000000000001"), Guid.Parse("00000000-0000-7000-b000-000000000001")),
            Guid.Parse($"00000000-0000-7000-8000-{100_000_000 + file:x12}"));
    }

    private static Guid AnalysisPublicId(long id) => Guid.Parse($"00000000-0000-7000-9000-{id:x12}");

    /// <summary>파일 n이 끝난 시각의 위치 토큰이다. KeysetCursor와 같은 정규 JSON의 base64url이다.</summary>
    private static string Cursor(long file) => Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(
        new { v = 1, id = AnalysisPublicId(file * 60 + 1), t = FirstAt.AddSeconds(30 * file).UtcTicks }));
}

file static class ResultExtensions
{
    public static void ThrowIfFailed(this IResultBase result)
    {
        if (result.IsFailed) throw new SqlBenchException(string.Join("; ", result.Errors.Select(error => error.Message)));
    }
}
