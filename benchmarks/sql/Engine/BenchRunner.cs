using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using CloudSharp.Benchmarks.Sql.Docker;
using CloudSharp.Benchmarks.Sql.Reporting;
using CloudSharp.Benchmarks.Sql.Scenarios;
using CloudSharp.Infrastructure.Persistence.DbContext;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace CloudSharp.Benchmarks.Sql.Engine;

/// <summary>
/// 케이스를 반복 실행하고 각 반복을 표시 문장으로 감싼다. 서버 로그에서 표시 사이의 문장을 그 반복의 실행으로 모으며,
/// 워밍업 반복은 버린다. 변형은 DDL을 적용해 같은 케이스를 측정한 뒤 항상 되돌린다.
/// </summary>
internal sealed partial class BenchRunner(ScenarioDatabase database, SqlBenchScenario scenario, TextWriter progress)
{
    private const string MarkerComment = "/* sqlbench-marker */";

    public async Task<BenchReport> RunAsync(
        ScenarioParameters parameters,
        IReadOnlyList<BenchCase> cases,
        IReadOnlyList<BenchVariant> variants,
        int runs,
        int warmup,
        CancellationToken cancellationToken)
    {
        var startedAt = DateTimeOffset.UtcNow;
        var stopwatch = Stopwatch.StartNew();
        var rowCounts = await RelationStats.ReadRowCountsAsync(database.ControlConnectionString, cancellationToken);
        var serverVersion = await ScalarAsync(database.ControlConnectionString, "SELECT current_setting('server_version')", cancellationToken);

        var results = new List<VariantResult> { await MeasureVariantAsync(null, cases, runs, warmup, rowCounts, cancellationToken) };
        foreach (var variant in variants)
        {
            results.Add(await MeasureVariantAsync(variant, cases, runs, warmup, rowCounts, cancellationToken));
        }

        results[0] = results[0] with { Cases = results[0].Cases.Select(result => Evaluate(result, cases)).ToArray() };
        var comparisons = results.Skip(1).Select(variant => Compare(results[0], variant)).ToArray();
        var relations = await RelationStats.ReadAsync(
            database.ControlConnectionString,
            results.SelectMany(variant => variant.Cases)
                .SelectMany(result => result.Statements)
                .SelectMany(statement => statement.Scans)
                .Select(scan => scan.Relation)
                .OfType<string>()
                .Distinct(StringComparer.Ordinal)
                .ToArray(),
            cancellationToken);

        return new BenchReport(
            Tool: "sqlbench",
            FormatVersion: 1,
            Scenario: scenario.Name,
            Description: scenario.Description,
            Database: database.Name,
            Fingerprint: database.Fingerprint,
            DatabaseReused: database.Reused,
            SeedSeconds: database.SeedSeconds,
            ServerVersion: serverVersion,
            StartedAt: startedAt,
            DurationSeconds: Math.Round(stopwatch.Elapsed.TotalSeconds, 1),
            Runs: runs,
            Warmup: warmup,
            Parameters: parameters.Values,
            ServerSettings: DockerPostgres.ServerSettings.ToDictionary(setting => setting.Key, setting => setting.Value, StringComparer.Ordinal),
            Variants: results,
            Comparisons: comparisons,
            Relations: relations);
    }

    private async Task<VariantResult> MeasureVariantAsync(
        BenchVariant? variant,
        IReadOnlyList<BenchCase> cases,
        int runs,
        int warmup,
        IReadOnlyDictionary<string, long> rowCounts,
        CancellationToken cancellationToken)
    {
        var name = variant?.Name ?? BenchVariant.BaselineName;
        progress.WriteLine($"[sqlbench] Measuring {name}: {cases.Count} case(s), {runs} run(s) after {warmup} warmup.");
        VariantResult result;
        try
        {
            if (variant is not null)
            {
                await ApplySqlAsync($"apply {name}", variant.ApplySql, cancellationToken);
                if (variant.AnalyzeAfterApply)
                {
                    await ScenarioDatabases.ExecuteAsync(database.ControlConnectionString, "ANALYZE", cancellationToken);
                }
            }

            await using var provider = PersistenceServices.Build(database.MeasureConnectionString, scenario.ConfigureServices);
            await WarmUpAsync(provider, cancellationToken);
            var caseResults = new List<CaseResult>();
            foreach (var benchCase in cases)
            {
                progress.WriteLine($"[sqlbench]   {name} / {benchCase.Id}");
                caseResults.Add(await MeasureCaseAsync(provider, name, benchCase, runs, warmup, rowCounts, cancellationToken));
            }

            result = new VariantResult(name, variant?.Description, null, caseResults);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            result = new VariantResult(name, variant?.Description, Describe(exception), []);
        }

        if (variant is not null)
        {
            try
            {
                await ApplySqlAsync($"revert {name}", variant.RevertSql, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                await ScenarioDatabases.MarkDirtyAsync(database, cancellationToken);
                var revertError = $"Revert failed, so the database will be reseeded on the next run: {Describe(exception)}";
                result = result with { Error = result.Error is null ? revertError : $"{result.Error}; {revertError}" };
            }
        }

        return result;
    }

    private async Task ApplySqlAsync(string label, string sql, CancellationToken cancellationToken)
    {
        var result = await DockerPostgres.PsqlAsync(database.Name, ["-q", "-f", "-"], standardInput: sql, cancellationToken: cancellationToken);
        if (!result.Succeeded)
        {
            throw new SqlBenchException($"{label} failed ({result.Describe()}).");
        }
    }

    /// <summary>타입 정보 적재처럼 첫 연결에만 있는 문장을 측정 밖으로 뺀다.</summary>
    private static async Task WarmUpAsync(ServiceProvider provider, CancellationToken cancellationToken)
    {
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database
            .ExecuteSqlRawAsync("SELECT 1 /* sqlbench-warmup */", cancellationToken);
    }

    private async Task<CaseResult> MeasureCaseAsync(
        ServiceProvider provider,
        string variantName,
        BenchCase benchCase,
        int runs,
        int warmup,
        IReadOnlyDictionary<string, long> rowCounts,
        CancellationToken cancellationToken)
    {
        var planLog = new PlanLog(database.AdminConnectionString);
        await planLog.MarkAsync(cancellationToken);
        var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6));
        var iterations = warmup + runs;
        var clientTimings = new List<double>();
        string? error = null;

        await using var marker = new NpgsqlConnection(database.MeasureConnectionString);
        await marker.OpenAsync(cancellationToken);
        await using var control = new NpgsqlConnection(database.ControlConnectionString);
        await control.OpenAsync(cancellationToken);
        try
        {
            for (var iteration = 0; iteration < iterations; iteration++)
            {
                if (iteration == warmup)
                {
                    await ExecuteAsync(control, "SELECT pg_stat_statements_reset()", cancellationToken);
                }

                await MarkAsync(marker, "begin", token, iteration, cancellationToken);
                var stopwatch = Stopwatch.StartNew();
                await ExecuteCaseAsync(provider, benchCase, cancellationToken);
                stopwatch.Stop();
                await MarkAsync(marker, "end", token, iteration, cancellationToken);
                if (iteration >= warmup)
                {
                    clientTimings.Add(stopwatch.Elapsed.TotalMilliseconds);
                }
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            error = Describe(exception);
        }

        await MarkAsync(marker, "done", token, iterations, cancellationToken);
        var logged = await planLog.ReadUntilAsync(MarkerText("done", token, iterations), cancellationToken);
        var planning = await ReadPlanningAsync(control, cancellationToken);
        var statements = BuildStatements(variantName, benchCase.Id, logged, token, warmup, planning, rowCounts);
        return new CaseResult(benchCase.Id, benchCase.Title, benchCase.Kind.ToString().ToLowerInvariant(),
            Stats.From(clientTimings), statements, [], error);
    }

    private async Task ExecuteCaseAsync(ServiceProvider provider, BenchCase benchCase, CancellationToken cancellationToken)
    {
        if (benchCase.Kind == BenchCaseKind.Port)
        {
            await using var scope = provider.CreateAsyncScope();
            var failure = await PortResult.GetFailureAsync(benchCase.PortInvocation!(scope.ServiceProvider, cancellationToken));
            if (failure is not null)
            {
                throw new SqlBenchException($"The port returned a failed result: {failure}");
            }

            return;
        }

        await using var connection = new NpgsqlConnection(database.MeasureConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(benchCase.SqlText, connection);
        foreach (var parameter in benchCase.SqlParameters)
        {
            command.Parameters.AddWithValue(parameter.Key, parameter.Value ?? DBNull.Value);
        }

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        do
        {
            while (await reader.ReadAsync(cancellationToken))
            {
            }
        }
        while (await reader.NextResultAsync(cancellationToken));
    }

    private IReadOnlyList<StatementResult> BuildStatements(
        string variantName,
        string caseId,
        IReadOnlyList<LoggedStatement> logged,
        string token,
        int warmup,
        IReadOnlyDictionary<long, double> planning,
        IReadOnlyDictionary<string, long> rowCounts)
    {
        var groups = new List<(string Text, List<LoggedStatement> Executions)>();
        var groupIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        int? current = null;
        var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var statement in logged)
        {
            if (statement.Database != database.Name)
            {
                continue;
            }

            var markerMatch = MarkerPattern().Match(statement.QueryText);
            if (markerMatch.Success)
            {
                if (markerMatch.Groups["token"].Value != token)
                {
                    continue;
                }

                var kind = markerMatch.Groups["kind"].Value;
                if (kind == "done")
                {
                    break;
                }

                current = kind == "begin" ? int.Parse(markerMatch.Groups["iteration"].Value, CultureInfo.InvariantCulture) : null;
                occurrences.Clear();
                continue;
            }

            if (current is not { } iteration || iteration < warmup || statement.QueryText.Contains("sqlbench-", StringComparison.Ordinal))
            {
                continue;
            }

            var text = Normalize(statement.QueryText);
            occurrences[text] = occurrences.GetValueOrDefault(text) + 1;
            var key = $"{text}\u0001{occurrences[text]}";
            if (!groupIndex.TryGetValue(key, out var index))
            {
                index = groups.Count;
                groupIndex[key] = index;
                groups.Add((text, []));
            }

            groups[index].Executions.Add(statement);
        }

        return groups.Select((group, index) =>
        {
            var ordered = group.Executions.OrderBy(execution => execution.DurationMs).ToArray();
            var representative = ordered[ordered.Length / 2];
            var plan = representative.Plan;
            var analysis = PlanAnalyzer.Analyze(plan, rowCounts);
            return new StatementResult(
                Ordinal: index + 1,
                QueryText: representative.QueryText.Trim(),
                Parameters: representative.QueryParameters,
                Executions: ordered.Length,
                ExecutionMs: Stats.From(ordered.Select(execution => execution.DurationMs).ToArray())!,
                PlanningMs: representative.QueryId is { } queryId && planning.TryGetValue(queryId, out var planningMs)
                    ? Math.Round(planningMs, 3)
                    : null,
                SharedHit: plan.SharedHit,
                SharedRead: plan.SharedRead,
                TempRead: plan.TempRead,
                TempWritten: plan.TempWritten,
                Rows: plan.ActualRows,
                Indexes: analysis.Indexes,
                Scans: analysis.Scans,
                Flags: analysis.Flags,
                PlanFile: $"plans/{variantName}/{caseId}.{index + 1}.txt")
            {
                RenderedPlan = PlanRenderer.Render(plan),
                RawPlanJson = representative.PlanJson,
            };
        }).ToArray();
    }

    /// <summary>
    /// pg_stat_statements의 계획 시간 평균을 auto_explain의 Query Identifier로 찾는다. 함수·트리거 안의 문장은
    /// 최상위 문장만 세는 기본 설정 때문에 계획 시간이 없다.
    /// </summary>
    private static async Task<IReadOnlyDictionary<long, double>> ReadPlanningAsync(NpgsqlConnection control, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            SELECT queryid, sum(total_plan_time) / sum(calls)
            FROM pg_stat_statements
            WHERE dbid = (SELECT oid FROM pg_database WHERE datname = current_database())
              AND calls > 0
              AND queryid IS NOT NULL
            GROUP BY queryid
            """,
            control);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var planning = new Dictionary<long, double>();
        while (await reader.ReadAsync(cancellationToken))
        {
            planning[reader.GetInt64(0)] = reader.GetDouble(1);
        }

        return planning;
    }

    private static CaseResult Evaluate(CaseResult result, IReadOnlyList<BenchCase> cases)
    {
        var benchCase = cases.First(candidate => candidate.Id == result.Id);
        var expectations = benchCase.Expectations.Select(expectation =>
        {
            if (result.Error is not null || result.Statements.Count == 0)
            {
                return new ExpectationResult(expectation.Description, false, "not evaluated: the case failed or sent no statements");
            }

            var outcome = expectation.Evaluate(result);
            return new ExpectationResult(expectation.Description, outcome.Passed, outcome.Detail);
        }).ToArray();
        return result with { Expectations = expectations };
    }

    private static VariantComparison Compare(VariantResult baseline, VariantResult variant) =>
        new(variant.Name, variant.Cases
            .Select(result => (Variant: result, Baseline: baseline.Cases.FirstOrDefault(candidate => candidate.Id == result.Id)))
            .Where(pair => pair.Baseline is not null)
            .Select(pair => new CaseComparison(
                pair.Variant.Id,
                pair.Baseline!.ExecutionMs,
                pair.Variant.ExecutionMs,
                pair.Baseline.SharedBuffers,
                pair.Variant.SharedBuffers,
                pair.Baseline.Statements.Count,
                pair.Variant.Statements.Count,
                pair.Variant.Indexes.Except(pair.Baseline.Indexes, StringComparer.Ordinal).ToArray(),
                pair.Baseline.Indexes.Except(pair.Variant.Indexes, StringComparer.Ordinal).ToArray()))
            .ToArray());

    private static async Task MarkAsync(NpgsqlConnection connection, string kind, string token, int iteration, CancellationToken cancellationToken) =>
        await ExecuteAsync(connection, $"SELECT '{MarkerText(kind, token, iteration)}' {MarkerComment}", cancellationToken);

    private static string MarkerText(string kind, string token, int iteration) =>
        string.Create(CultureInfo.InvariantCulture, $"sqlbench:{kind}:{token}:{iteration}");

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<string> ScalarAsync(string connectionString, string sql, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToString(await command.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture) ?? string.Empty;
    }

    private static string Normalize(string sql) => Whitespace().Replace(sql, " ").Trim();

    private static string Describe(Exception exception) =>
        exception is SqlBenchException ? exception.Message : $"{exception.GetType().Name}: {exception.Message}";

    [GeneratedRegex(@"sqlbench:(?<kind>begin|end|done):(?<token>[0-9a-f]+):(?<iteration>\d+)")]
    private static partial Regex MarkerPattern();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
