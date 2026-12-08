using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CloudSharp.Benchmarks.Sql.Reporting;

internal static class ArtifactPaths
{
    public static string RepositoryRoot { get; } = FindRepositoryRoot();

    public static string ScenarioDirectory(string scenario) => Path.Combine(RepositoryRoot, "artifacts", "sqlbench", scenario);

    public static string NewRunDirectory(string scenario) =>
        Path.Combine(ScenarioDirectory(scenario), DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));

    public static string Display(string path) => Path.GetRelativePath(RepositoryRoot, path).Replace('\\', '/');

    private static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(Directory.GetCurrentDirectory()); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "cloudsharp.sln")))
            {
                return directory.FullName;
            }
        }

        return Directory.GetCurrentDirectory();
    }
}

internal static class ReportWriter
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>report.json, summary.md, schema.sql과 문장마다 plans/의 텍스트 트리·원본 JSON을 쓴다.</summary>
    public static void Write(BenchReport report, string schemaSql, string summary, string directory)
    {
        Directory.CreateDirectory(directory);
        foreach (var variant in report.Variants)
        {
            foreach (var benchCase in variant.Cases)
            {
                foreach (var statement in benchCase.Statements)
                {
                    var path = Path.Combine(directory, statement.PlanFile.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.WriteAllText(path, PlanFileText(variant, benchCase, statement));
                    File.WriteAllText(Path.ChangeExtension(path, ".json"), statement.RawPlanJson);
                }
            }
        }

        File.WriteAllText(Path.Combine(directory, "report.json"), JsonSerializer.Serialize(report, JsonOptions));
        File.WriteAllText(Path.Combine(directory, "summary.md"), summary);
        File.WriteAllText(Path.Combine(directory, "schema.sql"), schemaSql);
    }

    private static string PlanFileText(VariantResult variant, CaseResult benchCase, StatementResult statement)
    {
        var text = new StringBuilder();
        text.AppendLine(CultureInfo.InvariantCulture,
            $"-- {variant.Name} / {benchCase.Id} / statement {statement.Ordinal} of {benchCase.Statements.Count}: {benchCase.Title}");
        text.AppendLine(CultureInfo.InvariantCulture,
            $"-- executions {statement.Executions}, execution ms median {statement.ExecutionMs.Median:0.###} (min {statement.ExecutionMs.Min:0.###}, max {statement.ExecutionMs.Max:0.###}), planning ms {Format(statement.PlanningMs)}");
        text.AppendLine(CultureInfo.InvariantCulture,
            $"-- median run: shared hit {statement.SharedHit:N0}, read {statement.SharedRead:N0}, temp read {statement.TempRead:N0}, written {statement.TempWritten:N0}, rows {statement.Rows:N0}");
        if (statement.Parameters is not null)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"-- parameters: {statement.Parameters}");
        }

        text.AppendLine(statement.QueryText.TrimEnd());
        text.AppendLine();
        text.Append(statement.RenderedPlan);
        if (statement.Flags.Count > 0)
        {
            text.AppendLine();
            foreach (var flag in statement.Flags)
            {
                text.AppendLine(CultureInfo.InvariantCulture, $"-- {flag.Code}: {flag.Message}");
            }
        }

        return text.ToString();
    }

    internal static string Format(double? value) => value is { } number ? number.ToString("0.###", CultureInfo.InvariantCulture) : "n/a";
}

/// <summary>하네스와 사람이 먼저 읽는 요약이다. 세부 계획은 plans/ 파일에 있다.</summary>
internal static class MarkdownSummary
{
    public static string Render(BenchReport report, string outputDirectory)
    {
        var text = new StringBuilder();
        text.AppendLine(CultureInfo.InvariantCulture, $"# sqlbench {report.Scenario}");
        text.AppendLine();
        text.AppendLine(report.Description);
        text.AppendLine();
        var seed = report.DatabaseReused ? "reused" : $"seeded in {report.SeedSeconds:0.0} s";
        text.AppendLine(CultureInfo.InvariantCulture,
            $"- database `{report.Database}` ({seed}), PostgreSQL {report.ServerVersion}, {report.Runs} run(s) after {report.Warmup} warmup, {report.DurationSeconds:0.0} s");
        if (report.Parameters.Count > 0)
        {
            text.AppendLine(CultureInfo.InvariantCulture,
                $"- parameters: {string.Join(", ", report.Parameters.Select(pair => $"{pair.Key}={pair.Value}"))}");
        }

        var directory = ArtifactPaths.Display(outputDirectory);
        text.AppendLine(CultureInfo.InvariantCulture, $"- report `{directory}/report.json`, plans `{directory}/plans/`, schema `{directory}/schema.sql`");
        text.AppendLine("- exec ms: server execution time per call (median, auto_explain). plan ms: pg_stat_statements mean. buffers: shared hit/read of the median run.");
        text.AppendLine("- client ms: wall time of the whole call in this tool (DI scope, EF, Docker networking). Compare it only between variants of one run.");

        foreach (var variant in report.Variants)
        {
            text.AppendLine();
            text.AppendLine(variant.Name == "baseline"
                ? "## baseline"
                : $"## variant `{variant.Name}`: {variant.Description}");
            if (variant.Error is not null)
            {
                text.AppendLine(CultureInfo.InvariantCulture, $"ERROR: {variant.Error}");
            }

            if (variant.Cases.Count == 0)
            {
                continue;
            }

            text.AppendLine();
            text.AppendLine("| case | stmts | exec ms | plan ms | client ms | buffers hit/read | indexes |");
            text.AppendLine("|---|---:|---:|---:|---:|---:|---|");
            foreach (var benchCase in variant.Cases)
            {
                text.AppendLine(CultureInfo.InvariantCulture,
                    $"| {benchCase.Id} | {benchCase.Statements.Count} | {benchCase.ExecutionMs:0.###} | {ReportWriter.Format(benchCase.PlanningMs)} | {ReportWriter.Format(benchCase.ClientMs?.Median)} | {benchCase.SharedHit:N0}/{benchCase.SharedRead:N0} | {(benchCase.Indexes.Count == 0 ? "-" : string.Join(", ", benchCase.Indexes))} |");
            }
        }

        foreach (var comparison in report.Comparisons)
        {
            text.AppendLine();
            text.AppendLine(CultureInfo.InvariantCulture, $"## `{comparison.Variant}` vs baseline");
            text.AppendLine();
            AppendComparisonTable(text, comparison.Cases.Select(change => (change.CaseId, change)));
        }

        var flags = report.Variants
            .SelectMany(variant => variant.Cases.SelectMany(benchCase => benchCase.Statements.SelectMany(statement =>
                statement.Flags.Select(flag => $"- {variant.Name} / {benchCase.Id} #{statement.Ordinal} {flag.Code}: {flag.Message}"))))
            .ToArray();
        text.AppendLine();
        text.AppendLine("## flags");
        text.AppendLine(flags.Length == 0 ? "- none" : string.Join(Environment.NewLine, flags));

        var expectations = report.Variants
            .SelectMany(variant => variant.Cases.SelectMany(benchCase => benchCase.Expectations.Select(expectation =>
                $"- {(expectation.Passed ? "PASS" : "FAIL")} {benchCase.Id}: {expectation.Description} ({expectation.Detail})")))
            .ToArray();
        if (expectations.Length > 0)
        {
            text.AppendLine();
            text.AppendLine("## expectations (baseline)");
            text.AppendLine(string.Join(Environment.NewLine, expectations));
        }

        var errors = report.Variants
            .SelectMany(variant => variant.Cases.Where(benchCase => benchCase.Error is not null)
                .Select(benchCase => $"- {variant.Name} / {benchCase.Id}: {benchCase.Error}"))
            .ToArray();
        if (errors.Length > 0)
        {
            text.AppendLine();
            text.AppendLine("## errors");
            text.AppendLine(string.Join(Environment.NewLine, errors));
        }

        if (report.Relations.Count > 0)
        {
            text.AppendLine();
            text.AppendLine("## relations");
            foreach (var relation in report.Relations)
            {
                var indexes = string.Join(", ", relation.Indexes.Select(index => $"{index.Name} {Bytes(index.Bytes)}"));
                text.AppendLine(CultureInfo.InvariantCulture,
                    $"- {relation.Name}: {relation.Rows:N0} rows, heap {Bytes(relation.HeapBytes)}, total {Bytes(relation.TotalBytes)}, {relation.Indexes.Count} indexes: {indexes}");
            }
        }

        return text.ToString();
    }

    public static void AppendComparisonTable(StringBuilder text, IEnumerable<(string Label, CaseComparison Change)> rows)
    {
        text.AppendLine("| case | exec ms | buffers | stmts | index changes |");
        text.AppendLine("|---|---|---|---|---|");
        foreach (var (label, change) in rows)
        {
            var indexChanges = change.IndexesAdded.Select(index => $"+{index}").Concat(change.IndexesRemoved.Select(index => $"-{index}")).ToArray();
            text.AppendLine(CultureInfo.InvariantCulture,
                $"| {label} | {change.BaselineMs:0.###} → {change.VariantMs:0.###} ({Ratio(change.BaselineMs, change.VariantMs)}) | {change.BaselineBuffers:N0} → {change.VariantBuffers:N0} ({Ratio(change.BaselineBuffers, change.VariantBuffers)}) | {change.BaselineStatements} → {change.VariantStatements} | {(indexChanges.Length == 0 ? "-" : string.Join(" ", indexChanges))} |");
        }
    }

    private static string Ratio(double before, double after)
    {
        if (before <= 0)
        {
            return after <= 0 ? "same" : "new";
        }

        var change = (after - before) / before * 100;
        return Math.Abs(change) < 0.5 ? "same" : $"{change:+0;-0}%";
    }

    private static string Bytes(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.0} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.0} MB",
        >= 1L << 10 => $"{bytes / (double)(1L << 10):0.0} kB",
        _ => $"{bytes} B",
    };
}

/// <summary>두 report.json을 케이스별로 비교한다. 코드 변경 전후처럼 변형으로 표현할 수 없는 비교에 쓴다.</summary>
internal static class ReportComparer
{
    public static string Compare(string beforePath, string afterPath)
    {
        var before = Load(beforePath);
        var after = Load(afterPath);
        var text = new StringBuilder();
        text.AppendLine(CultureInfo.InvariantCulture, $"# sqlbench compare {before.Scenario}");
        text.AppendLine();
        text.AppendLine(CultureInfo.InvariantCulture, $"- before `{ArtifactPaths.Display(before.Path)}` ({before.StartedAt}, `{before.Database}`)");
        text.AppendLine(CultureInfo.InvariantCulture, $"- after `{ArtifactPaths.Display(after.Path)}` ({after.StartedAt}, `{after.Database}`)");
        if (before.Database != after.Database)
        {
            text.AppendLine("- the databases differ (schema, seed or parameters changed), so data volumes may differ too.");
        }

        var rows = after.Cases
            .Where(pair => before.Cases.ContainsKey(pair.Key))
            .Select(pair =>
            {
                var old = before.Cases[pair.Key];
                var current = pair.Value;
                return (pair.Key, new CaseComparison(
                    pair.Key,
                    old.ExecutionMs,
                    current.ExecutionMs,
                    old.Buffers,
                    current.Buffers,
                    old.Statements,
                    current.Statements,
                    current.Indexes.Except(old.Indexes, StringComparer.Ordinal).ToArray(),
                    old.Indexes.Except(current.Indexes, StringComparer.Ordinal).ToArray()));
            })
            .ToArray();
        text.AppendLine("- buffers are deterministic for the same data; an exec ms change with equal buffers is timing noise.");
        text.AppendLine();
        if (rows.Length == 0)
        {
            text.AppendLine("No case appears in both reports. Run the same --case selection twice to compare.");
        }
        else
        {
            MarkdownSummary.AppendComparisonTable(text, rows);
        }

        AppendUnmatched(text, "only before", before.Cases.Keys.Except(after.Cases.Keys));
        AppendUnmatched(text, "only after", after.Cases.Keys.Except(before.Cases.Keys));
        return text.ToString();
    }

    private static void AppendUnmatched(StringBuilder text, string label, IEnumerable<string> keys)
    {
        var groups = keys
            .GroupBy(key => key.Contains(" / ", StringComparison.Ordinal) ? key[..key.IndexOf(" / ", StringComparison.Ordinal)] : "baseline")
            .Select(group => $"{group.Key} ({group.Count()} case(s))")
            .ToArray();
        if (groups.Length > 0)
        {
            text.AppendLine();
            text.AppendLine(CultureInfo.InvariantCulture, $"{label}: {string.Join(", ", groups)}");
        }
    }

    /// <summary>시나리오의 최근 두 실행 폴더를 돌려준다.</summary>
    public static (string Before, string After) LatestTwo(string scenario)
    {
        var directory = ArtifactPaths.ScenarioDirectory(scenario);
        var runs = Directory.Exists(directory)
            ? Directory.GetDirectories(directory).Where(run => File.Exists(Path.Combine(run, "report.json"))).Order(StringComparer.Ordinal).ToArray()
            : [];
        return runs.Length >= 2
            ? (runs[^2], runs[^1])
            : throw new SqlBenchException($"Need two runs of '{scenario}' under {ArtifactPaths.Display(directory)}; found {runs.Length}.");
    }

    private sealed record CaseSnapshot(double ExecutionMs, long Buffers, int Statements, IReadOnlyList<string> Indexes);

    private sealed record ReportSnapshot(string Path, string Scenario, string StartedAt, string Database, IReadOnlyDictionary<string, CaseSnapshot> Cases);

    private static ReportSnapshot Load(string path)
    {
        var file = Directory.Exists(path) ? System.IO.Path.Combine(path, "report.json") : path;
        if (!File.Exists(file))
        {
            throw new SqlBenchException($"Report {file} was not found.");
        }

        using var document = JsonDocument.Parse(File.ReadAllText(file));
        var root = document.RootElement;
        var cases = new Dictionary<string, CaseSnapshot>(StringComparer.Ordinal);
        foreach (var variant in root.GetProperty("variants").EnumerateArray())
        {
            var variantName = variant.GetProperty("name").GetString() ?? "?";
            foreach (var benchCase in variant.GetProperty("cases").EnumerateArray())
            {
                var key = variantName == "baseline"
                    ? benchCase.GetProperty("id").GetString() ?? "?"
                    : $"{variantName} / {benchCase.GetProperty("id").GetString()}";
                cases[key] = new CaseSnapshot(
                    benchCase.GetProperty("executionMs").GetDouble(),
                    benchCase.GetProperty("sharedBuffers").GetInt64(),
                    benchCase.GetProperty("statements").GetArrayLength(),
                    benchCase.GetProperty("indexes").EnumerateArray().Select(index => index.GetString() ?? string.Empty).ToArray());
            }
        }

        return new ReportSnapshot(
            System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(file))!,
            root.GetProperty("scenario").GetString() ?? "?",
            root.GetProperty("startedAt").ToString(),
            root.GetProperty("database").GetString() ?? "?",
            cases);
    }
}
