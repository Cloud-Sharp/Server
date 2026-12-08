using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CloudSharp.Benchmarks.Sql.Reporting;

namespace CloudSharp.Benchmarks.Sql.Engine;

/// <summary>
/// EXPLAIN (ANALYZE, BUFFERS, FORMAT JSON) 노드다. ActualRows·TotalTimeMs·RowsRemoved*는 PostgreSQL처럼 loop당 평균이고,
/// HeapFetches와 버퍼는 모든 loop의 합계다(버퍼는 자식 포함).
/// </summary>
internal sealed record PlanNode(
    string NodeType,
    string? JoinType,
    string? Relation,
    string? Alias,
    string? Index,
    string? SubplanName,
    string? CteName,
    double ActualRows,
    double Loops,
    double TotalTimeMs,
    long SharedHit,
    long SharedRead,
    long TempRead,
    long TempWritten,
    double RowsRemovedByFilter,
    double RowsRemovedByJoinFilter,
    double HeapFetches,
    IReadOnlyList<KeyValuePair<string, string>> Details,
    IReadOnlyList<PlanNode> Children)
{
    public double TotalRows => ActualRows * Loops;

    public bool IsScan => Relation is not null || Index is not null;

    public string Describe()
    {
        var text = new StringBuilder(NodeType);
        if (JoinType is not null && JoinType != "Inner")
        {
            text.Append(CultureInfo.InvariantCulture, $" ({JoinType})");
        }

        if (Index is not null)
        {
            text.Append(CultureInfo.InvariantCulture, $" using {Index}");
        }

        if (Relation is not null)
        {
            text.Append(CultureInfo.InvariantCulture, $" on {Relation}");
            if (Alias is not null && Alias != Relation)
            {
                text.Append(CultureInfo.InvariantCulture, $" {Alias}");
            }
        }

        return text.ToString();
    }

    public IEnumerable<PlanNode> Walk()
    {
        yield return this;
        foreach (var descendant in Children.SelectMany(child => child.Walk()))
        {
            yield return descendant;
        }
    }
}

internal static class PlanParser
{
    private static readonly string[] DetailFields =
    [
        "Index Cond", "Recheck Cond", "Filter", "Join Filter", "Hash Cond", "Merge Cond", "Cache Key",
        "Sort Key", "Sort Method", "Sort Space Type", "Group Key", "Strategy",
    ];

    public static PlanNode Parse(JsonElement node)
    {
        var details = new List<KeyValuePair<string, string>>();
        foreach (var field in DetailFields)
        {
            if (node.TryGetProperty(field, out var value))
            {
                details.Add(KeyValuePair.Create(field, value.ValueKind == JsonValueKind.Array
                    ? string.Join(", ", value.EnumerateArray().Select(item => item.ToString()))
                    : value.ToString()));
            }
        }

        foreach (var field in new[] { "Cache Hits", "Cache Misses", "Cache Evictions", "Sort Space Used" })
        {
            if (node.TryGetProperty(field, out var value))
            {
                details.Add(KeyValuePair.Create(field, value.ToString()));
            }
        }

        return new PlanNode(
            NodeType: Text(node, "Node Type") ?? "?",
            JoinType: Text(node, "Join Type"),
            Relation: Text(node, "Relation Name"),
            Alias: Text(node, "Alias"),
            Index: Text(node, "Index Name"),
            SubplanName: Text(node, "Subplan Name"),
            CteName: Text(node, "CTE Name"),
            ActualRows: Number(node, "Actual Rows"),
            Loops: Number(node, "Actual Loops"),
            TotalTimeMs: Number(node, "Actual Total Time"),
            SharedHit: (long)Number(node, "Shared Hit Blocks"),
            SharedRead: (long)Number(node, "Shared Read Blocks"),
            TempRead: (long)Number(node, "Temp Read Blocks"),
            TempWritten: (long)Number(node, "Temp Written Blocks"),
            RowsRemovedByFilter: Number(node, "Rows Removed by Filter"),
            RowsRemovedByJoinFilter: Number(node, "Rows Removed by Join Filter"),
            HeapFetches: Number(node, "Heap Fetches"),
            Details: details,
            Children: node.TryGetProperty("Plans", out var plans) && plans.ValueKind == JsonValueKind.Array
                ? plans.EnumerateArray().Select(Parse).ToArray()
                : []);
    }

    private static string? Text(JsonElement node, string name) =>
        node.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static double Number(JsonElement node, string name) =>
        node.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : 0;
}

internal sealed record PlanAnalysis(IReadOnlyList<string> Indexes, IReadOnlyList<ScanInfo> Scans, IReadOnlyList<PlanFlag> Flags);

/// <summary>계획에서 스캔과 인덱스를 모으고, 성능 문제의 흔한 신호를 플래그로 표시한다. 플래그는 판단의 출발점이지 결론이 아니다.</summary>
internal static partial class PlanAnalyzer
{
    public const long LargeTableRows = 10_000;
    private const double ManyRows = 1_000;
    private const double ManyLoops = 1_000;

    public static PlanAnalysis Analyze(PlanNode root, IReadOnlyDictionary<string, long> relationRows)
    {
        var nodes = root.Walk().ToArray();
        var scans = nodes.Where(node => node.IsScan)
            .Select(node => new ScanInfo(
                node.NodeType,
                node.Relation,
                node.Alias,
                node.Index,
                node.Loops,
                node.TotalRows,
                node.RowsRemovedByFilter * node.Loops,
                node.HeapFetches,
                node.SharedHit,
                node.SharedRead))
            .ToArray();
        var indexes = nodes.Select(node => node.Index).OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

        var flags = new List<PlanFlag>();
        foreach (var node in nodes)
        {
            var removed = (node.RowsRemovedByFilter + node.RowsRemovedByJoinFilter) * node.Loops;
            if (node.NodeType == "Seq Scan" && node.Relation is { } relation
                && relationRows.TryGetValue(relation, out var tableRows) && tableRows >= LargeTableRows)
            {
                flags.Add(new PlanFlag("SEQ_SCAN_LARGE",
                    $"{node.Describe()} reads a {tableRows:N0}-row table: {node.TotalRows:N0} rows kept, {removed:N0} removed over {node.Loops:N0} loop(s)."));
            }

            if (removed >= ManyRows && removed >= 10 * Math.Max(1, node.TotalRows))
            {
                flags.Add(new PlanFlag("FILTER_WASTE",
                    $"{node.Describe()} discarded {removed:N0} rows by filter and kept {node.TotalRows:N0}. The index does not cover the filter: {FilterText(node)}"));
            }

            if (node.IsScan && node.Loops >= ManyLoops)
            {
                flags.Add(new PlanFlag("LOOP_FANOUT",
                    $"{node.Describe()} ran {node.Loops:N0} times ({node.TotalRows:N0} rows in total, {node.SharedHit + node.SharedRead:N0} buffers). The outer side feeds one probe per row."));
            }

            if (node.NodeType == "Index Only Scan" && node.HeapFetches >= 100 && node.HeapFetches >= 0.1 * Math.Max(1, node.TotalRows))
            {
                flags.Add(new PlanFlag("HEAP_FETCHES",
                    $"{node.Describe()} fetched {node.HeapFetches:N0} heap tuples for {node.TotalRows:N0} rows. The visibility map is stale; VACUUM would make it index-only."));
            }

            if (node.TempWritten > 0 || node.Details.Any(detail => detail is { Key: "Sort Space Type", Value: "Disk" }))
            {
                flags.Add(new PlanFlag("TEMP_SPILL",
                    $"{node.Describe()} spilled to disk ({node.TempWritten:N0} temp blocks written). work_mem is too small for it."));
            }
        }

        flags.AddRange(DuplicateSubplans(nodes));
        return new PlanAnalysis(indexes, scans, flags);
    }

    private static string FilterText(PlanNode node) =>
        string.Join("; ", node.Details.Where(detail => detail.Key is "Filter" or "Join Filter").Select(detail => detail.Value));

    /// <summary>
    /// 같은 서브쿼리가 SELECT 목록과 WHERE처럼 여러 곳에서 각각 실행되면 SubPlan이 같은 모양으로 둘 이상 생긴다.
    /// 별칭의 _1 같은 접미사는 무시하고 비교한다.
    /// </summary>
    private static IEnumerable<PlanFlag> DuplicateSubplans(IReadOnlyList<PlanNode> nodes) =>
        nodes.Where(node => node.SubplanName?.StartsWith("SubPlan", StringComparison.Ordinal) == true)
            .GroupBy(Signature)
            .Where(group => group.Select(node => node.SubplanName).Distinct().Count() > 1)
            .Select(group => new PlanFlag("DUPLICATE_SUBPLAN",
                $"{string.Join(" and ", group.Select(node => node.SubplanName).Distinct())} have the same plan, so one subquery runs {group.Count()} times per evaluation. "
                + $"Together they ran {group.Sum(node => node.Loops):N0} loop(s) and used {group.Sum(node => node.SharedHit + node.SharedRead):N0} buffers."));

    private static string Signature(PlanNode node)
    {
        var details = string.Join("|", node.Details
            .Where(detail => detail.Key is "Index Cond" or "Recheck Cond" or "Filter" or "Join Filter" or "Hash Cond" or "Merge Cond")
            .Select(detail => $"{detail.Key}={NormalizeIdentifiers(detail.Value)}"));
        return $"{node.NodeType}:{node.Relation}:{node.Index}:{details}[{string.Join(",", node.Children.Select(Signature))}]";
    }

    private static string NormalizeIdentifiers(string text) =>
        PlanNumberSuffix().Replace(AliasSuffix().Replace(text, "$1"), "$1");

    [GeneratedRegex(@"\b([A-Za-z_][A-Za-z_]*?)_\d+\b")]
    private static partial Regex AliasSuffix();

    [GeneratedRegex(@"\b((?:Sub|Init)Plan) \d+\b")]
    private static partial Regex PlanNumberSuffix();
}

internal static class PlanRenderer
{
    /// <summary>EXPLAIN 텍스트와 비슷한 트리로 그린다. rows=N×L은 loop당 행 수와 loop 수다.</summary>
    public static string Render(PlanNode root)
    {
        var text = new StringBuilder();
        Render(root, 0, text);
        return text.ToString();
    }

    private static void Render(PlanNode node, int depth, StringBuilder text)
    {
        var indent = new string(' ', depth * 4);
        var label = node.Describe();
        if (node.SubplanName is not null)
        {
            label = $"[{node.SubplanName}] {label}";
        }

        if (node.CteName is not null)
        {
            label = $"{label} (CTE {node.CteName})";
        }

        var rows = node.Loops > 1
            ? $"rows={node.ActualRows:0.##}×{node.Loops:N0} ({node.TotalRows:N0} total)"
            : $"rows={node.ActualRows:N0}";
        text.Append(CultureInfo.InvariantCulture,
            $"{indent}-> {label}  {rows}  time={node.TotalTimeMs:0.###}ms  buffers hit={node.SharedHit:N0} read={node.SharedRead:N0}");
        if (node.TempRead > 0 || node.TempWritten > 0)
        {
            text.Append(CultureInfo.InvariantCulture, $" temp read={node.TempRead:N0} written={node.TempWritten:N0}");
        }

        text.AppendLine();
        foreach (var detail in node.Details)
        {
            text.Append(CultureInfo.InvariantCulture, $"{indent}      {detail.Key}: {detail.Value}");
            if (detail.Key == "Filter" && node.RowsRemovedByFilter > 0)
            {
                text.Append(CultureInfo.InvariantCulture, $"  (removed {node.RowsRemovedByFilter * node.Loops:N0})");
            }

            if (detail.Key == "Join Filter" && node.RowsRemovedByJoinFilter > 0)
            {
                text.Append(CultureInfo.InvariantCulture, $"  (removed {node.RowsRemovedByJoinFilter * node.Loops:N0})");
            }

            text.AppendLine();
        }

        if (node.NodeType == "Index Only Scan")
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"{indent}      Heap Fetches: {node.HeapFetches:N0}");
        }

        foreach (var child in node.Children)
        {
            Render(child, depth + 1, text);
        }
    }
}
