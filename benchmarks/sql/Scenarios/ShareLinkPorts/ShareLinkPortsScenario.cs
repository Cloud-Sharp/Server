using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Tokens;
using CloudSharp.Core.Domain.ShareLinks;
using FluentResults;
using Microsoft.Extensions.DependencyInjection;

namespace CloudSharp.Benchmarks.Sql.Scenarios.ShareLinkPorts;

/// <summary>
/// 공유 링크 포트 RP-82~94를 잰다. 링크 20만 개가 1년에 걸쳐 쌓였고, 끝난 링크는 90일 동안 남아 있는 상태다.
/// [Share Link Repository](../../../../docs/repositories/share-link-repositories.md)
/// </summary>
internal sealed class ShareLinkPortsScenario : SqlBenchScenario
{
    private const long BigMount = 1;
    private const long SmallMount = 2;
    private const long HotTargetMount = 3;
    private const long TypicalMount = 60;

    private static readonly DateTimeOffset Now = new(2026, 12, 22, 0, 0, 0, TimeSpan.Zero);
    private static readonly ShareLinkStatus[] Live = [ShareLinkStatus.Active, ShareLinkStatus.Disabled];

    public override string Name => "share-link-ports";

    public override string Description =>
        "Share link ports RP-82~94 on 200k links: one mount with 20k of them, 90 days of ended links and purge targets.";

    public override string SeedFile => "Scenarios/ShareLinkPorts/seed.sql";

    public override IReadOnlyDictionary<string, string> DefaultParameters { get; } = new Dictionary<string, string>
    {
        ["files"] = "250000",
        ["links"] = "200000",
    };

    public override void Define(ScenarioBuilder builder, ScenarioParameters parameters)
    {
        var links = parameters.GetInt64("links");
        // 10의 배수 링크는 Mount 1에 있다. 중간 링크는 약 반년 전에 만들어졌다.
        var middle = links / 2;
        var deepFileLink = links + 1061;

        builder.Port("rp-82-read", "RP-82 ReadAsync: one link of the 20k mount", (services, ct) =>
                services.GetRequiredService<IShareLinkReader>().ReadAsync(BigMount, PublicId(middle), ct))
            .ExpectStatementCount(1).ExpectMaxSharedBuffers(50);

        var cursor = Cursor(middle, Now.AddDays(-365.0 * (links - middle + 1) / links));
        // 상태마다 목록 인덱스에서 한 페이지씩만 읽는다. Mount의 링크를 모두 읽던 이전 쿼리는 6,300~6,500버퍼였다.
        List("rp-83-big-first", "20k-link mount, default statuses, first page", BigMount, Live)
            .ExpectIndex("idx_share_links_listing").ExpectMaxSharedBuffers(1_000);
        List("rp-83-big-middle", "20k-link mount, default statuses, middle page", BigMount, Live, cursor: cursor)
            .ExpectIndex("idx_share_links_listing").ExpectMaxSharedBuffers(1_000);
        List("rp-83-big-oldest", "20k-link mount, default statuses, oldest first", BigMount, Live, descending: false)
            .ExpectIndex("idx_share_links_listing").ExpectMaxSharedBuffers(1_000);
        List("rp-83-big-all", "20k-link mount, all statuses", BigMount, Enum.GetValues<ShareLinkStatus>())
            .ExpectIndex("idx_share_links_listing").ExpectMaxSharedBuffers(1_000);
        List("rp-83-big-revoked", "20k-link mount, revoked", BigMount, [ShareLinkStatus.Revoked]);
        List("rp-83-big-disabled", "20k-link mount, disabled (5%)", BigMount, [ShareLinkStatus.Disabled]);
        List("rp-83-big-expired", "20k-link mount, expired", BigMount, [ShareLinkStatus.Expired])
            .ExpectIndex("idx_share_links_listing").ExpectMaxSharedBuffers(1_000);
        List("rp-83-big-target", "20k-link mount, links of one file", BigMount, Live, target: PublicId(20_000_001))
            .ExpectNoSeqScan("share_links").ExpectMaxSharedBuffers(500);
        List("rp-83-big-creator", "20k-link mount, links of one creator", BigMount, Live, creator: 7);
        List("rp-83-typical-first", "typical mount, first page", TypicalMount, Live)
            .ExpectIndex("idx_share_links_listing").ExpectMaxSharedBuffers(1_000);
        List("rp-83-small-first", "200-link mount, first page", SmallMount, Live)
            .ExpectIndex("idx_share_links_listing").ExpectMaxSharedBuffers(1_000);

        Write("rp-84-add", "RP-84 AddAsync and save", async (services, ct) =>
        {
            var link = ShareLink.Create(1, BigMount, 1, Hash(-1), ShareLinkTarget.File(1, BigMount, 20_000_001),
                Policy("bench"), null, Now).Value;
            return (await services.GetRequiredService<IShareLinkWriter>().AddAsync(link, ct)).ToResult();
        });
        Write("rp-85-title", "RP-82 then RP-85: change the title and save", (services, ct) =>
            UpdateAsync(services, deepFileLink, link => link.UpdatePolicy(Policy("renamed"), Now), ct));
        Write("rp-85-revoke", "RP-82 then RP-85: revoke and save", (services, ct) =>
            UpdateAsync(services, deepFileLink, link => link.Revoke(Now), ct));

        Access("rp-86-file-depth-3", "RP-86 FindByTokenHashAsync: file below 3 folders",
            (reader, ct) => reader.FindByTokenHashAsync(Hash(links + 1001), ct)).ExpectIndex("ux_share_links_token_hash");
        Access("rp-86-file-depth-100", "RP-86 FindByTokenHashAsync: file below 100 folders",
            (reader, ct) => reader.FindByTokenHashAsync(Hash(deepFileLink), ct));
        Access("rp-86-unknown", "RP-86 FindByTokenHashAsync: unknown token",
            (reader, ct) => reader.FindByTokenHashAsync(Hash(-1), ct));
        Access("rp-87-file-depth-3", "RP-87 FindByIdAsync: file below 3 folders",
            (reader, ct) => reader.FindByIdAsync(links + 1001, ct)).ExpectIndex("pk_share_links");

        Count("rp-88-attempt", "RP-88 IncrementAttemptAsync", async (counter, ct) =>
            await counter.IncrementAttemptAsync(middle, ct));
        Count("rp-89-completed", "RP-89 TryIncrementCompletedAsync", async (counter, ct) =>
            (await counter.TryIncrementCompletedAsync(middle, ct)).ToResult());
        Count("rp-90-touch", "RP-90 TouchAccessAsync: stale", async (counter, ct) =>
            await counter.TouchAccessAsync(middle, Now.AddDays(1), ct));
        Count("rp-90-recent", "RP-90 TouchAccessAsync: nothing to change", async (counter, ct) =>
            await counter.TouchAccessAsync(middle, Now.AddDays(-364), ct));

        Due("rp-91-none", "nothing due", Now.AddDays(-1));
        Due("rp-91-steady", "about 260 due", Now);
        Due("rp-91-backlog", "30 days not processed", Now.AddDays(30));

        Revoke("rp-92-typical", "RP-92 RevokeForPurgedTargetsAsync: 100 files of the 20k mount", BigMount,
            Enumerable.Range(1, 250).Where(g => g % 10 < 4).Take(100).Select(g => 10_000_000L + g));
        Revoke("rp-92-unlinked", "RP-92 RevokeForPurgedTargetsAsync: 100 files without links", BigMount,
            Enumerable.Range(1, 100).Select(g => 40_000_000L + g * 25 + 1));
        Revoke("rp-92-many-links", "RP-92 RevokeForPurgedTargetsAsync: 100 files with 10 links each", HotTargetMount,
            Enumerable.Range(1, 100).Select(g => 30_000_000L + g));

        Clean("rp-93-none", "RP-93 DeleteEndedAsync: nothing due", (cleaner, ct) => EndedAsync(cleaner, -92, ct));
        Clean("rp-93-daily", "RP-93 DeleteEndedAsync: one day due, batch 100", (cleaner, ct) => EndedAsync(cleaner, -90, ct));
        Clean("rp-93-backlog", "RP-93 DeleteEndedAsync: 30 days due, batch 100", (cleaner, ct) => EndedAsync(cleaner, -61, ct));
        Clean("rp-94-daily", "RP-94 DeleteForPurgedContentAsync: one day of purged files",
            (cleaner, ct) => cleaner.DeleteForPurgedContentAsync(Now.AddDays(-30), ct)).ExpectNoSeqScan("share_links");

        builder.Variant("listing-created-index", "add (mount_id, created_at, public_id) for RP-83's order",
            apply: "CREATE INDEX tmp_share_links_created ON share_links (mount_id, created_at, public_id);",
            revert: "DROP INDEX tmp_share_links_created;");
        builder.Variant("revoked-at-index", "add a partial (revoked_at, id) index for RP-93",
            apply: "CREATE INDEX tmp_share_links_revoked ON share_links (revoked_at, id) WHERE status = 'REVOKED';",
            revert: "DROP INDEX tmp_share_links_revoked;");
        builder.Variant("due-index", "add a partial (expires_at, id) index on live links for RP-91",
            apply: "CREATE INDEX tmp_share_links_due ON share_links (expires_at, id) WHERE status IN ('ACTIVE', 'DISABLED') AND expires_at IS NOT NULL;",
            revert: "DROP INDEX tmp_share_links_due;");

        BenchCase List(string id, string title, long mountId, IReadOnlyList<ShareLinkStatus> statuses, Guid? target = null,
            long? creator = null, string? cursor = null, bool descending = true) =>
            builder.Port(id, $"RP-83 ReadPageAsync: {title}", (services, ct) => services.GetRequiredService<IShareLinkListReader>()
                .ReadPageAsync(new ShareLinkListCriteria(mountId, Now, statuses, target, creator, cursor, 50, descending), ct));

        BenchCase Access(string id, string title, Func<IShareLinkAccessReader, CancellationToken, Task<Result<ShareLinkAccessSnapshot?>>> read) =>
            builder.Port(id, title, (services, ct) => read(services.GetRequiredService<IShareLinkAccessReader>(), ct))
                .ExpectStatementCount(1);

        void Count(string id, string title, Func<IShareLinkDownloadCounter, CancellationToken, Task<Result>> count) =>
            builder.PortInRollbackTransaction(id, title, async (services, ct) =>
                (await count(services.GetRequiredService<IShareLinkDownloadCounter>(), ct)).ThrowIfFailed());

        void Due(string id, string title, DateTimeOffset now) =>
            builder.Port(id, $"RP-91 ReadDueAsync: {title}, batch 100", (services, ct) =>
                services.GetRequiredService<IShareLinkMaintenanceReader>().ReadDueAsync(now, 100, ct));

        void Revoke(string id, string title, long mountId, IEnumerable<long> fileIds)
        {
            var spaceId = mountId <= 2 ? 1 : 2 + (mountId - 3) / 5;
            var targets = fileIds.Select(fileId => ShareLinkTarget.File(spaceId, mountId, fileId)).ToArray();
            Write(id, title, (services, ct) =>
                services.GetRequiredService<IShareLinkRevoker>().RevokeForPurgedTargetsAsync(targets, Now, ct));
        }

        BenchCase Clean(string id, string title, Func<IShareLinkCleaner, CancellationToken, Task<Result>> clean) =>
            builder.PortInRollbackTransaction(id, title, async (services, ct) =>
                (await clean(services.GetRequiredService<IShareLinkCleaner>(), ct)).ThrowIfFailed());

        void Write(string id, string title, Func<IServiceProvider, CancellationToken, Task<Result>> write) =>
            builder.PortInRollbackTransaction(id, title, async (services, ct) =>
            {
                (await write(services, ct)).ThrowIfFailed();
                (await services.GetRequiredService<IUnitOfWork>().SaveChangesAsync(ct)).ThrowIfFailed();
            });
    }

    private static async Task<Result> EndedAsync(IShareLinkCleaner cleaner, int days, CancellationToken ct) =>
        (await cleaner.DeleteEndedAsync(Now.AddDays(days), 100, ct)).ToResult();

    private static async Task<Result> UpdateAsync(
        IServiceProvider services, long linkId, Func<ShareLink, Result> change, CancellationToken ct)
    {
        var read = await services.GetRequiredService<IShareLinkReader>().ReadAsync(BigMount, PublicId(linkId), ct);
        var link = read.Value!.Link;
        var version = link.Version;
        var changed = change(link);
        return changed.IsFailed
            ? changed
            : await services.GetRequiredService<IShareLinkWriter>().UpdateAsync(link, version, ct);
    }

    private static ShareLinkPolicy Policy(string title) => new(title);

    /// <summary>저장 계층 위치 토큰은 정규 JSON의 base64url이다. 형식이 바뀌면 포트가 CURSOR_INVALID를 돌려줘 케이스가 실패한다.</summary>
    private static string Cursor(long linkId, DateTimeOffset createdAt) => Base64Url.EncodeToString(
        Encoding.UTF8.GetBytes($$"""{"v":1,"id":"{{PublicId(linkId)}}","t":{{createdAt.UtcTicks}}}"""));

    /// <summary>seed와 같은 식으로 만든 가짜 token 해시다.</summary>
    private static TokenHash Hash(long linkId) => TokenHash.Reconstitute(
        (Md5(linkId.ToString()) + Md5($"sqlbench{linkId}"))[..43]);

    private static string Md5(string text) => Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(text)));

    private static Guid PublicId(long id) => Guid.Parse($"00000000-0000-7000-8000-{id:x12}");
}

file static class ResultExtensions
{
    public static void ThrowIfFailed(this IResultBase result)
    {
        if (result.IsFailed) throw new SqlBenchException(string.Join("; ", result.Errors.Select(error => error.Message)));
    }
}
