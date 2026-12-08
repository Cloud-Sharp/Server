using System.Text.Json.Serialization;

namespace CloudSharp.Benchmarks.Sql.Reporting;

internal sealed record Stats(double Median, double Min, double Max)
{
    public static Stats? From(IReadOnlyCollection<double> values)
    {
        if (values.Count == 0)
        {
            return null;
        }

        var sorted = values.Order().ToArray();
        var middle = sorted.Length / 2;
        var median = sorted.Length % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
        return new Stats(Math.Round(median, 3), Math.Round(sorted[0], 3), Math.Round(sorted[^1], 3));
    }
}

internal sealed record BenchReport(
    string Tool,
    int FormatVersion,
    string Scenario,
    string Description,
    string Database,
    string Fingerprint,
    bool DatabaseReused,
    double? SeedSeconds,
    string ServerVersion,
    DateTimeOffset StartedAt,
    double DurationSeconds,
    int Runs,
    int Warmup,
    IReadOnlyDictionary<string, string> Parameters,
    IReadOnlyDictionary<string, string> ServerSettings,
    IReadOnlyList<VariantResult> Variants,
    IReadOnlyList<VariantComparison> Comparisons,
    IReadOnlyList<RelationInfo> Relations)
{
    public bool HasErrors => Variants.Any(variant => variant.Error is not null || variant.Cases.Any(benchCase => benchCase.Error is not null));

    public bool HasFailedExpectations =>
        Variants.SelectMany(variant => variant.Cases).SelectMany(benchCase => benchCase.Expectations).Any(expectation => !expectation.Passed);
}

internal sealed record VariantResult(string Name, string? Description, string? Error, IReadOnlyList<CaseResult> Cases);

/// <summary>케이스 한 번의 호출에서 서버가 실행한 문장들이다. 합계는 문장별 중앙값과 중앙값 실행의 버퍼를 더한다.</summary>
internal sealed record CaseResult(
    string Id,
    string Title,
    string Kind,
    Stats? ClientMs,
    IReadOnlyList<StatementResult> Statements,
    IReadOnlyList<ExpectationResult> Expectations,
    string? Error)
{
    public double ExecutionMs => Math.Round(Statements.Sum(statement => statement.ExecutionMs.Median), 3);

    public double? PlanningMs => Statements.Any(statement => statement.PlanningMs is not null)
        ? Math.Round(Statements.Sum(statement => statement.PlanningMs ?? 0), 3)
        : null;

    public long SharedHit => Statements.Sum(statement => statement.SharedHit);

    public long SharedRead => Statements.Sum(statement => statement.SharedRead);

    public long SharedBuffers => SharedHit + SharedRead;

    public IReadOnlyList<string> Indexes => Statements.SelectMany(statement => statement.Indexes)
        .Distinct(StringComparer.Ordinal)
        .Order(StringComparer.Ordinal)
        .ToArray();
}

internal sealed record StatementResult(
    int Ordinal,
    string QueryText,
    string? Parameters,
    int Executions,
    Stats ExecutionMs,
    double? PlanningMs,
    long SharedHit,
    long SharedRead,
    long TempRead,
    long TempWritten,
    double Rows,
    IReadOnlyList<string> Indexes,
    IReadOnlyList<ScanInfo> Scans,
    IReadOnlyList<PlanFlag> Flags,
    string PlanFile)
{
    [JsonIgnore]
    public string RenderedPlan { get; init; } = string.Empty;

    [JsonIgnore]
    public string RawPlanJson { get; init; } = string.Empty;
}

/// <summary>스캔 노드다. Rows·RemovedByFilter·HeapFetches는 모든 loop의 합계다.</summary>
internal sealed record ScanInfo(
    string Node,
    string? Relation,
    string? Alias,
    string? Index,
    double Loops,
    double Rows,
    double RemovedByFilter,
    double HeapFetches,
    long SharedHit,
    long SharedRead);

internal sealed record PlanFlag(string Code, string Message);

internal sealed record ExpectationResult(string Description, bool Passed, string Detail);

internal sealed record RelationInfo(string Name, long Rows, long HeapBytes, long TotalBytes, IReadOnlyList<IndexInfo> Indexes);

internal sealed record IndexInfo(string Name, string Definition, long Bytes);

internal sealed record VariantComparison(string Variant, IReadOnlyList<CaseComparison> Cases);

internal sealed record CaseComparison(
    string CaseId,
    double BaselineMs,
    double VariantMs,
    long BaselineBuffers,
    long VariantBuffers,
    int BaselineStatements,
    int VariantStatements,
    IReadOnlyList<string> IndexesAdded,
    IReadOnlyList<string> IndexesRemoved);
