using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CloudSharp.Core.Abstractions.Persistence.FileAnalyses;
using CloudSharp.Core.Abstractions.Persistence.Tags;
using CloudSharp.Core.UseCases.Tags.Listings;
using FluentResults;
using Microsoft.Extensions.DependencyInjection;

namespace CloudSharp.Benchmarks.Sql.Scenarios.TagPorts;

/// <summary>
/// Tag reader 포트(RP-48~52·54·57)를 Tag 2만 개와 파일 20만 개가 있는 Space에서 측정한다. writer(RP-53·55·56)는 아직
/// 스켈레톤이라 케이스가 없다. 기대 조건은 2026-12 검토에서 정한 동작을 고정한다. RP-48 cursor 페이지는 행 값 비교로
/// 경계부터 읽어 첫 페이지와 같은 버퍼만 쓰고(Tag Repository 기본값 4), 활성 Tag의 이름 조회는 모두 부분 유일 인덱스
/// ux_tags_space_name을 쓴다(기본값 5). EF 관례 FK 인덱스 제거는 검토만 하고 적용하지 않은 안이라 변형으로 남긴다.
/// NAME cursor는 실제 Tag의 PublicId에 이름 경계 "80"을 붙인 값이다.
/// [Tag Repository](../../../../docs/repositories/tag-repositories.md)
/// </summary>
internal sealed class TagPortsScenario : SqlBenchScenario
{
    private const long SpaceId = 1;

    /// <summary>링크 7개와 자동 태그 1개, 제거한 연결 2개가 있는 파일이다(f % 8 = 7, f % 10 = 5).</summary>
    private const long TaggedFileId = 100_015;

    /// <summary>이름 cursor의 경계 값이다. 이름은 md5 앞 6자리로 시작하므로 대략 가운데다.</summary>
    private const string MiddleName = "80";

    /// <summary>CREATED_AT 한 페이지의 버퍼 상한이다. 101행은 heap 10여 페이지에 모여 있다.</summary>
    private const long CreatedAtPageBuffers = 40;

    /// <summary>NAME 한 페이지의 버퍼 상한이다. 이름 순서는 heap 순서와 무관해 행마다 heap을 한 번씩 읽는다.</summary>
    private const long NamePageBuffers = 150;

    private static readonly DateTimeOffset FirstCreatedAt = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public override string Name => "tag-ports";

    public override string Description =>
        "Tag readers RP-48~52/54/57 on a Space with 20k tags (14% DELETED, random NAME order, 15 automatic tags) "
        + "among 120k tags in 98 Spaces, and 200k files with about 960k links (8% removed).";

    public override string SeedFile => "Scenarios/TagPorts/seed.sql";

    public override IReadOnlyDictionary<string, string> DefaultParameters { get; } = new Dictionary<string, string>
    {
        ["tags"] = "20000",
        ["files"] = "200000",
    };

    public override void Define(ScenarioBuilder builder, ScenarioParameters parameters)
    {
        var tags = parameters.GetInt64("tags");
        var middle = ActiveOrdinal(tags / 2);
        var deep = ActiveOrdinal(tags / 20);

        // RP-48 목록. 기본 요청은 CREATED_AT 내림차순 50개다. cursor 케이스는 최대 한도 100개로 잰다.
        builder.Port("rp-48-created-desc-first", "RP-48 default request: CREATED_AT descending, first page of 50",
                (services, cancellationToken) => ReadPageAsync(services, null, 50, TagListSort.CreatedAt, true, cancellationToken))
            .ExpectIndex("idx_tags_space_status_created")
            .ExpectMaxSharedBuffers(CreatedAtPageBuffers);
        builder.Port("rp-48-created-desc-middle", "RP-48 CREATED_AT descending, page of 100 after the middle tag",
                (services, cancellationToken) => ReadPageAsync(
                    services, CreatedAtCursor(middle), 100, TagListSort.CreatedAt, true, cancellationToken))
            .ExpectIndex("idx_tags_space_status_created")
            .ExpectMaxSharedBuffers(CreatedAtPageBuffers);
        builder.Port("rp-48-created-desc-deep", "RP-48 CREATED_AT descending, page of 100 near the oldest tag (95% skipped)",
                (services, cancellationToken) => ReadPageAsync(
                    services, CreatedAtCursor(deep), 100, TagListSort.CreatedAt, true, cancellationToken))
            .ExpectIndex("idx_tags_space_status_created")
            .ExpectMaxSharedBuffers(CreatedAtPageBuffers);
        builder.Port("rp-48-created-asc-middle", "RP-48 CREATED_AT ascending, page of 100 after the middle tag",
                (services, cancellationToken) => ReadPageAsync(
                    services, CreatedAtCursor(middle), 100, TagListSort.CreatedAt, false, cancellationToken))
            .ExpectIndex("idx_tags_space_status_created")
            .ExpectMaxSharedBuffers(CreatedAtPageBuffers);
        builder.Port("rp-48-name-asc-first", "RP-48 NAME ascending, first page of 100",
                (services, cancellationToken) => ReadPageAsync(services, null, 100, TagListSort.Name, false, cancellationToken))
            .ExpectIndex("ux_tags_space_name")
            .ExpectMaxSharedBuffers(NamePageBuffers);
        builder.Port("rp-48-name-asc-middle", "RP-48 NAME ascending, page of 100 after the middle name",
                (services, cancellationToken) => ReadPageAsync(
                    services, NameCursor(MiddleName, middle), 100, TagListSort.Name, false, cancellationToken))
            .ExpectIndex("ux_tags_space_name")
            .ExpectMaxSharedBuffers(NamePageBuffers);
        builder.Port("rp-48-name-desc-middle", "RP-48 NAME descending, page of 100 after the middle name",
                (services, cancellationToken) => ReadPageAsync(
                    services, NameCursor(MiddleName, middle), 100, TagListSort.Name, true, cancellationToken))
            .ExpectIndex("ux_tags_space_name")
            .ExpectMaxSharedBuffers(NamePageBuffers);

        // RP-49 상세와 RP-50·51 잠금 조회. 잠금 조회는 트랜잭션 안에서 부르고 롤백한다.
        builder.Port("rp-49-read", "RP-49 ITagReader.ReadAsync: one tag by PublicId",
                (services, cancellationToken) => services.GetRequiredService<ITagReader>()
                    .ReadAsync(SpaceId, TagPublicId(middle), cancellationToken))
            .ExpectIndex("ux_tags_public_id")
            .ExpectStatementCount(1);
        builder.PortInRollbackTransaction("rp-50-lock-one", "RP-50 ReadForUpdateAsync: one tag (TG-04/05)",
                (services, cancellationToken) => services.GetRequiredService<ITagReader>()
                    .ReadForUpdateAsync(SpaceId, [TagPublicId(middle)], cancellationToken))
            .ExpectIndex("ux_tags_public_id");
        builder.PortInRollbackTransaction("rp-50-lock-merge", "RP-50 ReadForUpdateAsync: merge target and 20 sources (TG-06)",
                (services, cancellationToken) => services.GetRequiredService<ITagReader>()
                    .ReadForUpdateAsync(SpaceId, ActiveTagPublicIds(middle, 21), cancellationToken))
            .ExpectIndex("ux_tags_public_id");
        builder.PortInRollbackTransaction("rp-51-share-twenty", "RP-51 ReadActiveForShareAsync: 20 tags of a file (TG-07)",
                (services, cancellationToken) => services.GetRequiredService<ITagReader>()
                    .ReadActiveForShareAsync(SpaceId, ActiveTagPublicIds(deep, 20), cancellationToken))
            .ExpectIndex("ux_tags_public_id");

        // RP-52 이름 점유 확인. TG-03은 제외할 Tag가 없고, TG-04는 변경 중인 Tag 자신을 뺀다.
        builder.Port("rp-52-exists", "RP-52 ExistsAsync: a taken name, nothing excluded (TG-03)",
                (services, cancellationToken) => services.GetRequiredService<ITagNameConflictReader>()
                    .ExistsAsync(SpaceId, NormalizedName(6 * middle), null, cancellationToken))
            .ExpectIndex("ux_tags_space_name");
        builder.Port("rp-52-exists-excluding-self", "RP-52 ExistsAsync: the tag's own name, itself excluded (TG-04)",
                (services, cancellationToken) => services.GetRequiredService<ITagNameConflictReader>()
                    .ExistsAsync(SpaceId, NormalizedName(6 * middle), 6 * middle, cancellationToken))
            .ExpectIndex("ux_tags_space_name");

        // RP-54 파일 연결. 연결 8개와 제거한 연결 2개가 서로 다른 heap 페이지에 있다.
        builder.Port("rp-54-file-links", "RP-54 IFileTagReader.ReadActiveAsync: 8 live and 2 removed links",
                (services, cancellationToken) => services.GetRequiredService<IFileTagReader>()
                    .ReadActiveAsync(TaggedFileId, cancellationToken))
            .ExpectIndex("ux_file_tags_file_tag_live");

        // RP-57 자동 태그 조회. FA-02 반영 트랜잭션 안에서 부른다.
        builder.PortInRollbackTransaction("rp-57-by-key", "RP-57 FindByKeyForShareAsync: magika:image",
                (services, cancellationToken) => services.GetRequiredService<IFileAnalysisAutoTagReader>()
                    .FindByKeyForShareAsync(SpaceId, "magika:image", cancellationToken))
            .ExpectIndex("ux_tags_space_auto_tag_key");
        builder.PortInRollbackTransaction("rp-57-by-name", "RP-57 FindActiveByNameForUpdateAsync: IMAGE",
                (services, cancellationToken) => services.GetRequiredService<IFileAnalysisAutoTagReader>()
                    .FindActiveByNameForUpdateAsync(SpaceId, "IMAGE", cancellationToken))
            .ExpectIndex("ux_tags_space_name");

        // reader는 EF 관례 FK 인덱스를 쓰지 않는다. 남길지는 writer(RP-55·56)와 삭제 흐름의 FK 확인과 함께 정한다.
        builder.Variant("no-ef-fk-indexes",
            "drop the five FK indexes EF adds by convention on tags and file_tags, to see whether any reader uses them",
            apply: """
                DROP INDEX "IX_tags_created_by_user_id";
                DROP INDEX "IX_file_tags_created_by_user_id";
                DROP INDEX "IX_file_tags_file_id_mount_id";
                DROP INDEX "IX_file_tags_mount_id_space_id";
                DROP INDEX "IX_file_tags_tag_id_space_id";
                """,
            revert: """
                CREATE INDEX "IX_tags_created_by_user_id" ON tags (created_by_user_id);
                CREATE INDEX "IX_file_tags_created_by_user_id" ON file_tags (created_by_user_id);
                CREATE INDEX "IX_file_tags_file_id_mount_id" ON file_tags (file_id, mount_id);
                CREATE INDEX "IX_file_tags_mount_id_space_id" ON file_tags (mount_id, space_id);
                CREATE INDEX "IX_file_tags_tag_id_space_id" ON file_tags (tag_id, space_id);
                """);
    }

    private static Task<Result<TagReadPage>> ReadPageAsync(
        IServiceProvider services,
        string? cursor,
        int limit,
        TagListSort sort,
        bool descending,
        CancellationToken cancellationToken) =>
        services.GetRequiredService<ITagListReader>()
            .ReadPageAsync(SpaceId, cursor, limit, sort, descending, cancellationToken);

    /// <summary>Space 1의 k번째 Tag가 DELETED(k % 7 = 0)이면 바로 앞의 ACTIVE Tag 순번을 돌려준다.</summary>
    private static long ActiveOrdinal(long ordinal) => ordinal % 7 == 0 ? ordinal - 1 : ordinal;

    /// <summary>순번 <paramref name="start"/>부터 ACTIVE Tag <paramref name="count"/>개의 PublicId다.</summary>
    private static Guid[] ActiveTagPublicIds(long start, int count)
    {
        var ids = new List<Guid>(count);
        for (var ordinal = start; ids.Count < count; ordinal++)
        {
            if (ordinal % 7 != 0)
            {
                ids.Add(TagPublicId(ordinal));
            }
        }

        return [.. ids];
    }

    /// <summary>seed.sql과 같은 Space 1의 k번째 Tag(id 6k) PublicId다.</summary>
    private static Guid TagPublicId(long ordinal) =>
        Guid.Parse(string.Create(CultureInfo.InvariantCulture, $"00000000-0000-7000-9000-{6 * ordinal:x12}"));

    /// <summary>seed.sql과 같은 사용자 Tag의 비교 이름이다.</summary>
    private static string NormalizedName(long tagId)
    {
        var hash = Convert.ToHexStringLower(MD5.HashData(Encoding.ASCII.GetBytes(tagId.ToString(CultureInfo.InvariantCulture))));
        return string.Create(CultureInfo.InvariantCulture, $"{hash[..6].ToUpperInvariant()}-{tagId}");
    }

    /// <summary>seed.sql과 같은 Space 1의 k번째 Tag 생성 시각이다.</summary>
    private static DateTimeOffset CreatedAt(long ordinal) => FirstCreatedAt.AddSeconds(6 * ordinal / 12 * 2);

    /// <summary>TagListCursor와 같은 정규 JSON·base64url 형식의 CREATED_AT 위치 토큰이다.</summary>
    private static string CreatedAtCursor(long ordinal) =>
        Encode(JsonSerializer.SerializeToUtf8Bytes(new { v = 1, id = TagPublicId(ordinal), t = CreatedAt(ordinal).UtcTicks }));

    /// <summary>TagListCursor와 같은 정규 JSON·base64url 형식의 NAME 위치 토큰이다.</summary>
    private static string NameCursor(string normalizedName, long ordinal) =>
        Encode(JsonSerializer.SerializeToUtf8Bytes(new { v = 1, id = TagPublicId(ordinal), n = normalizedName }));

    private static string Encode(byte[] json) =>
        Convert.ToBase64String(json).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
