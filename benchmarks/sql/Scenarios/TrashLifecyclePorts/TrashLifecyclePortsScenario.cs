using System.Buffers.Text;
using System.Text;
using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using CloudSharp.Core.Abstractions.Persistence.Trash;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Domain.TrashOperations;
using CloudSharp.Core.UseCases.Contents;
using CloudSharp.Core.UseCases.Contents.Dtos;
using CloudSharp.Core.UseCases.Trash;
using CloudSharp.Core.UseCases.Trash.Listings;
using CloudSharp.Infrastructure.Persistence.DbContext;
using FluentResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CloudSharp.Benchmarks.Sql.Scenarios.TrashLifecyclePorts;

/// <summary>
/// 휴지통 조회·감사·보존 정리 포트(RP-73~81)를, 매일 비슷한 양이 휴지통에 들어가고 영구 삭제되는 정상 상태에서 잰다.
/// 정리 케이스는 하루치와 밀린 11일치를 같은 데이터에서 기준 시각만 바꿔 비교한다.
/// [Trash Repository](../../../../docs/repositories/trash-repositories.md)
/// </summary>
internal sealed class TrashLifecyclePortsScenario : SqlBenchScenario
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 0, 0, 0, TimeSpan.Zero);

    public override string Name => "trash-lifecycle-ports";

    public override string Description =>
        "Trash reads, audit writes and retention cleanup (RP-73~81) in a steady state: 31 days of trashed and purged content "
        + "next to live files, one mount with 40% of the trash and one mount with a single 50k-file trashed folder.";

    public override string SeedFile => "Scenarios/TrashLifecyclePorts/seed.sql";

    public override IReadOnlyDictionary<string, string> DefaultParameters { get; } = new Dictionary<string, string>
    {
        ["live_files"] = "500000",
        ["file_roots_per_day"] = "500",
        ["folder_roots_per_day"] = "25",
        ["wide_files"] = "50000",
        ["failed_operations"] = "2000",
        ["share_links"] = "100000",
        ["audit_events"] = "200000",
    };

    // SH-14가 없어 운영 DI에 등록하지 않은 포트다. TR-09의 두 번째 단계를 재려고 여기서만 등록한다.
    public override void ConfigureServices(IServiceCollection services) =>
        services.AddScoped(typeof(IShareLinkCleaner), typeof(AppDbContext).Assembly.GetType(
            "CloudSharp.Infrastructure.Persistence.Repositories.ShareLinks.ShareLinkCleaner", throwOnError: true)!);

    public override void Define(ScenarioBuilder builder, ScenarioParameters parameters)
    {
        Operations("rp-73-by-public-id", "RP-73 ReadAsync: one operation of the Space",
            (reader, ct) => reader.ReadAsync(1, PublicId(MiddleRoot), ct));
        Operations("rp-74-none", "RP-74 FindUnfinishedAsync: a trashed file whose operations are finished",
            (reader, ct) => reader.FindUnfinishedAsync(1, MiddleRoot, TrashOperationType.Purge, ct));
        Operations("rp-74-failed", "RP-74 FindUnfinishedAsync: a file with one FAILED operation",
            (reader, ct) => reader.FindUnfinishedAsync(1, 10020060, TrashOperationType.Trash, ct));
        Operations("rp-75-first", "RP-75 ReadFailedPageAsync: first page",
            (reader, ct) => reader.ReadFailedPageAsync(null, 50, ct));
        Operations("rp-75-middle", "RP-75 ReadFailedPageAsync: middle page",
            (reader, ct) => reader.ReadFailedPageAsync(
                Token($$"""{"v":1,"id":"{{PublicId(500_001_035)}}","t":{{Now.AddDays(-45.1035).UtcTicks}}}"""), 50, ct));

        // 첫 페이지는 통계에 따라 1.2만이나 3.1만 버퍼를 읽는 두 계획 중 하나가 된다. 상한은 둘 다 허용하고, 모든 루트에 부모와
        // 크기를 붙이던 이전 쿼리(5.97만)는 막는다.
        var middle = Token(
            $$"""{"version":1,"sort":"TRASHED_AT","group":"FILE","value":{{Now.AddDays(-15.2).UtcTicks}},"publicId":"{{PublicId(MiddleRoot)}}"}""");
        List("rp-76-default-first", "mount with 6.5k roots, default order, first page", 1).ExpectMaxSharedBuffers(35_000);
        List("rp-76-default-middle", "mount with 6.5k roots, default order, middle page", 1, cursor: middle);
        List("rp-76-folders", "mount with 6.5k roots, folders only", 1, ContentEntryTypeFilter.Folder);
        List("rp-76-name", "mount with 6.5k roots, by name", 1, sort: TrashListSort.Name, descending: false);
        List("rp-76-size", "mount with 6.5k roots, by size", 1, sort: TrashListSort.Size);
        List("rp-76-wide-tree", "mount with 21 roots, one of them holding 50k files", 2).ExpectMaxSharedBuffers(1_500);
        List("rp-76-small-mount", "mount with about 100 roots", 3).ExpectMaxSharedBuffers(1_500);

        Retention("rp-77-due", "525 roots due", 30).ExpectIndex("idx_entries_trashed_at").ExpectMaxSharedBuffers(10_000);
        Retention("rp-77-none", "nothing due", 31).ExpectIndex("idx_entries_trashed_at").ExpectMaxSharedBuffers(1_000);

        Write("rp-78-request", "RP-78 RecordRequestAsync and save", (services, ct) =>
            services.GetRequiredService<ITrashOperationAuditWriter>().RecordRequestAsync(Operation, ct));
        Write("rp-79-restart", "RP-79 RecordRestartAsync and save", (services, ct) =>
            services.GetRequiredService<ITrashOperationAuditWriter>().RecordRestartAsync(Operation, 1, "storage recovered", ct));

        Cleanup("rp-80-daily", "RP-80 DeleteCompletedOperationsAsync: one day due", (services, ct) =>
            services.GetRequiredService<IPurgedContentCleaner>().DeleteCompletedOperationsAsync(Now.AddDays(-14), ct));
        Cleanup("rp-80-backlog", "RP-80 DeleteCompletedOperationsAsync: 11 days due", (services, ct) =>
            services.GetRequiredService<IPurgedContentCleaner>().DeleteCompletedOperationsAsync(Now.AddDays(-4), ct));
        Cleanup("tr-09-links", "TR-09 DeleteForPurgedContentAsync: links of one day of purged content", (services, ct) =>
            services.GetRequiredService<IShareLinkCleaner>().DeleteForPurgedContentAsync(Now.AddDays(-30), ct))
            .ExpectNoSeqScan("share_links");
        Cleanup("rp-81-none", "RP-81 DeleteExpiredContentAsync: nothing due", (services, ct) =>
            services.GetRequiredService<IPurgedContentCleaner>().DeleteExpiredContentAsync(Now.AddDays(-31), ct));
        Cleanup("rp-81-daily", "RP-81 DeleteExpiredContentAsync: one day (3,000 entries) due", (services, ct) =>
            services.GetRequiredService<IPurgedContentCleaner>().DeleteExpiredContentAsync(Now.AddDays(-30), ct));
        Cleanup("rp-81-backlog", "RP-81 DeleteExpiredContentAsync: 11 days (33,000 entries) due", (services, ct) =>
            services.GetRequiredService<IPurgedContentCleaner>().DeleteExpiredContentAsync(Now.AddDays(-20), ct));

        builder.Variant("no-trashed-at-index", "drop the partial index that RP-77 uses",
            apply: "DROP INDEX idx_entries_trashed_at;",
            revert: "CREATE INDEX idx_entries_trashed_at ON directory_entries (trashed_at, id) WHERE lifecycle_status = 'TRASHED';");

        void Operations<T>(string id, string title, Func<ITrashOperationReader, CancellationToken, Task<T>> read) =>
            builder.Port(id, title, (services, ct) => read(services.GetRequiredService<ITrashOperationReader>(), ct));

        BenchCase List(string id, string title, long mountId, ContentEntryTypeFilter type = ContentEntryTypeFilter.All,
            TrashListSort sort = TrashListSort.TrashedAt, bool descending = true, string? cursor = null) =>
            builder.Port(id, $"RP-76 ReadPageAsync: {title}", (services, ct) => services.GetRequiredService<ITrashListReader>()
                .ReadPageAsync(mountId <= 2 ? 1 : 2, mountId, cursor, 50, type, sort, descending, ct));

        BenchCase Retention(string id, string title, int days) =>
            builder.Port(id, $"RP-77 ReadExpiredAsync: {title}", (services, ct) =>
                services.GetRequiredService<ITrashRetentionReader>().ReadExpiredAsync(Now.AddDays(-days), ct));

        void Write(string id, string title, Func<IServiceProvider, CancellationToken, Task<Result>> record) =>
            builder.PortInRollbackTransaction(id, title, async (services, ct) =>
            {
                (await record(services, ct)).ThrowIfFailed();
                (await services.GetRequiredService<IUnitOfWork>().SaveChangesAsync(ct)).ThrowIfFailed();
            });

        // 외래 키 확인은 지우는 행마다 문장 하나라서 모두 남기면 보고서가 수만 건이 된다. 정리 문장만 남기고, 외래 키 확인에
        // 든 시간은 원본 계획의 Triggers에서 본다.
        BenchCase Cleanup(string id, string title, Func<IServiceProvider, CancellationToken, Task<Result>> clean) =>
            builder.PortInRollbackTransaction(id, title, async (services, ct) =>
            {
                await services.GetRequiredService<AppDbContext>().Database.ExecuteSqlRawAsync(
                    "SET LOCAL auto_explain.log_nested_statements = off /* sqlbench-setup */", ct);
                (await clean(services, ct)).ThrowIfFailed();
            });
    }

    /// <summary>Mount 1에서 15일 전에 휴지통으로 옮긴 파일이다. 작업 ID는 루트 항목 ID와 같다.</summary>
    private const long MiddleRoot = 115_200_000;

    private static readonly TrashOperationSnapshot Operation = new(
        600_000_001, Guid.CreateVersion7(), 1, 1, 1, TrashOperationType.Trash, 10_000_010,
        new TrashTarget(ContentEntryType.File, PublicId(10_000_010)), TrashOperationStatus.Pending, 0, 0, null, Now, Now);

    /// <summary>저장 계층 위치 토큰은 정규 JSON의 base64url이다. 형식이 바뀌면 포트가 CURSOR_INVALID를 돌려줘 케이스가 실패한다.</summary>
    private static string Token(string json) => Base64Url.EncodeToString(Encoding.UTF8.GetBytes(json));

    private static Guid PublicId(long id) => Guid.Parse($"00000000-0000-7000-8000-{id:x12}");
}

file static class ResultExtensions
{
    public static void ThrowIfFailed(this IResultBase result)
    {
        if (result.IsFailed) throw new SqlBenchException(string.Join("; ", result.Errors.Select(error => error.Message)));
    }
}
