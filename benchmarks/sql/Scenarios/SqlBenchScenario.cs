using System.Globalization;
using System.Text.RegularExpressions;
using CloudSharp.Benchmarks.Sql.Reporting;
using CloudSharp.Core.Abstractions.Transactions;
using FluentResults;
using Microsoft.Extensions.DependencyInjection;

namespace CloudSharp.Benchmarks.Sql.Scenarios;

/// <summary>
/// 측정 시나리오 하나다. seed SQL로 데이터를 만들고, 실제 포트 호출이나 SQL 문장을 케이스로 측정하며,
/// 인덱스·쿼리를 바꾼 변형을 기준선과 비교한다. 파생 클래스는 매개변수 없는 생성자를 두면 자동으로 등록된다.
/// </summary>
internal abstract partial class SqlBenchScenario
{
    /// <summary>CLI에서 쓰는 kebab-case 이름이다.</summary>
    public abstract string Name { get; }

    public abstract string Description { get; }

    /// <summary>도구 출력 폴더 기준의 seed 파일 경로다. psql로 실행하며 매개변수는 psql 변수(<c>:name</c>)로 넘긴다.</summary>
    public abstract string SeedFile { get; }

    /// <summary>seed와 케이스가 쓰는 매개변수 기본값이다. <c>--param name=value</c>로 바꾸며 DB 재사용 판단에 들어간다.</summary>
    public virtual IReadOnlyDictionary<string, string> DefaultParameters { get; } = new Dictionary<string, string>();

    /// <summary>측정용 서비스 컬렉션에 <c>AddPostgreSqlPersistence</c> 외의 서비스가 필요하면 추가한다.</summary>
    public virtual void ConfigureServices(IServiceCollection services)
    {
    }

    public abstract void Define(ScenarioBuilder builder, ScenarioParameters parameters);

    public string ReadSeedSql()
    {
        var path = Path.Combine(AppContext.BaseDirectory, SeedFile);
        if (!File.Exists(path))
        {
            throw new SqlBenchException($"Seed file '{SeedFile}' of scenario '{Name}' was not found at {path}.");
        }

        return File.ReadAllText(path);
    }

    public ScenarioBuilder Build(ScenarioParameters parameters)
    {
        var builder = new ScenarioBuilder();
        Define(builder, parameters);
        return builder;
    }

    internal static bool IsValidId(string value) => IdPattern().IsMatch(value);

    [GeneratedRegex("^[a-z0-9]+(?:-[a-z0-9]+)*$")]
    private static partial Regex IdPattern();
}

internal sealed class ScenarioParameters
{
    public ScenarioParameters(IReadOnlyDictionary<string, string> defaults, IReadOnlyDictionary<string, string> overrides)
    {
        var unknown = overrides.Keys.Where(key => !defaults.ContainsKey(key)).ToArray();
        if (unknown.Length > 0)
        {
            throw new SqlBenchException(
                $"Unknown parameter(s) {string.Join(", ", unknown)}. Known: {(defaults.Count == 0 ? "none" : string.Join(", ", defaults.Keys))}.");
        }

        Values = defaults
            .Select(pair => KeyValuePair.Create(pair.Key, overrides.TryGetValue(pair.Key, out var value) ? value : pair.Value))
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .ToDictionary(StringComparer.Ordinal);
    }

    public IReadOnlyDictionary<string, string> Values { get; }

    public string Get(string name) =>
        Values.TryGetValue(name, out var value) ? value : throw new SqlBenchException($"Parameter '{name}' is not defined.");

    public long GetInt64(string name) =>
        long.TryParse(Get(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : throw new SqlBenchException($"Parameter '{name}' must be an integer.");

    public int GetInt32(string name) => checked((int)GetInt64(name));
}

internal sealed class ScenarioBuilder
{
    private readonly List<BenchCase> cases = [];
    private readonly List<BenchVariant> variants = [];

    public IReadOnlyList<BenchCase> Cases => cases;

    public IReadOnlyList<BenchVariant> Variants => variants;

    /// <summary>DI로 꺼낸 실제 포트를 호출한다. FluentResults 실패를 돌려주면 케이스 오류로 기록한다.</summary>
    public BenchCase Port(string id, string title, Func<IServiceProvider, CancellationToken, Task> invoke) =>
        Add(new BenchCase(id, title, BenchCaseKind.Port, invoke, null, null));

    /// <summary>
    /// 활성 트랜잭션이 필요한 포트(잠금·쓰기)를 <see cref="ITransactionExecutor"/> 안에서 호출하고 롤백한다.
    /// 반복 측정 사이에 데이터가 바뀌지 않는다.
    /// </summary>
    public BenchCase PortInRollbackTransaction(string id, string title, Func<IServiceProvider, CancellationToken, Task> invoke) =>
        Add(new BenchCase(id, title, BenchCaseKind.Port, (services, cancellationToken) =>
            RunAndRollBackAsync(services, invoke, cancellationToken), null, null));

    /// <summary>SQL 문장을 측정 연결로 그대로 실행한다. 매개변수는 <c>@name</c>으로 참조한다.</summary>
    public BenchCase Sql(string id, string title, string sql, IReadOnlyDictionary<string, object?>? parameters = null) =>
        Add(new BenchCase(id, title, BenchCaseKind.Sql, null, sql, parameters ?? new Dictionary<string, object?>()));

    /// <summary>
    /// 기준선 뒤에 DDL을 적용해 같은 케이스를 다시 측정한다. <paramref name="revert"/>는 seed 직후 상태로 되돌려야 하며
    /// 측정이 실패해도 실행한다.
    /// </summary>
    public BenchVariant Variant(string name, string description, string apply, string revert, bool analyzeAfterApply = true)
    {
        if (!SqlBenchScenario.IsValidId(name) || name == BenchVariant.BaselineName)
        {
            throw new SqlBenchException($"Variant name '{name}' must be kebab-case and not '{BenchVariant.BaselineName}'.");
        }

        if (variants.Any(variant => variant.Name == name))
        {
            throw new SqlBenchException($"Variant '{name}' is defined twice.");
        }

        var variant = new BenchVariant(name, description, apply, revert, analyzeAfterApply);
        variants.Add(variant);
        return variant;
    }

    private BenchCase Add(BenchCase benchCase)
    {
        if (!SqlBenchScenario.IsValidId(benchCase.Id))
        {
            throw new SqlBenchException($"Case id '{benchCase.Id}' must be kebab-case.");
        }

        if (cases.Any(existing => existing.Id == benchCase.Id))
        {
            throw new SqlBenchException($"Case '{benchCase.Id}' is defined twice.");
        }

        cases.Add(benchCase);
        return benchCase;
    }

    private static async Task RunAndRollBackAsync(
        IServiceProvider services,
        Func<IServiceProvider, CancellationToken, Task> invoke,
        CancellationToken cancellationToken)
    {
        var executor = services.GetRequiredService<ITransactionExecutor>();
        string? failure = null;
        await executor.ExecuteAsync(
            async transactionCancellationToken =>
            {
                failure = await PortResult.GetFailureAsync(invoke(services, transactionCancellationToken));
                return Result.Fail("sqlbench rolls back measured transactions.");
            },
            cancellationToken: cancellationToken);
        if (failure is not null)
        {
            throw new SqlBenchException($"The port returned a failed result: {failure}");
        }
    }
}

internal enum BenchCaseKind
{
    Port,
    Sql,
}

internal sealed class BenchCase(
    string id,
    string title,
    BenchCaseKind kind,
    Func<IServiceProvider, CancellationToken, Task>? port,
    string? sql,
    IReadOnlyDictionary<string, object?>? sqlParameters)
{
    private readonly List<BenchExpectation> expectations = [];

    public string Id { get; } = id;

    public string Title { get; } = title;

    public BenchCaseKind Kind { get; } = kind;

    public Func<IServiceProvider, CancellationToken, Task>? PortInvocation { get; } = port;

    public string? SqlText { get; } = sql;

    public IReadOnlyDictionary<string, object?> SqlParameters { get; } = sqlParameters ?? new Dictionary<string, object?>();

    public IReadOnlyList<BenchExpectation> Expectations => expectations;

    /// <summary>기준선의 어떤 문장이든 이 인덱스를 써야 한다.</summary>
    public BenchCase ExpectIndex(string indexName) =>
        Expect($"uses index {indexName}", result => result.Indexes.Contains(indexName, StringComparer.Ordinal)
            ? new ExpectationOutcome(true, $"indexes: {string.Join(", ", result.Indexes)}")
            : new ExpectationOutcome(false, $"indexes used: {(result.Indexes.Count == 0 ? "none" : string.Join(", ", result.Indexes))}"));

    /// <summary>이 테이블을 순차 스캔하지 않아야 한다.</summary>
    public BenchCase ExpectNoSeqScan(string relation) =>
        Expect($"no Seq Scan on {relation}", result =>
        {
            var seqScans = result.Statements.SelectMany(statement => statement.Scans)
                .Count(scan => scan.Node == "Seq Scan" && scan.Relation == relation);
            return new ExpectationOutcome(seqScans == 0, $"{seqScans} Seq Scan node(s)");
        });

    /// <summary>모든 문장의 공유 버퍼 접근(hit + read) 합계 상한이다. 시간보다 안정적인 지표다.</summary>
    public BenchCase ExpectMaxSharedBuffers(long maxBuffers) =>
        Expect($"shared buffers <= {maxBuffers:N0}", result =>
            new ExpectationOutcome(result.SharedBuffers <= maxBuffers, $"{result.SharedBuffers:N0} shared buffers"));

    public BenchCase ExpectStatementCount(int count) =>
        Expect($"{count} statement(s) per call", result =>
            new ExpectationOutcome(result.Statements.Count == count, $"{result.Statements.Count} statement(s)"));

    /// <summary>서버 실행 시간 중앙값 합계의 상한이다. 시간은 흔들리므로 넉넉하게 잡는다.</summary>
    public BenchCase ExpectMaxExecutionMs(double maxMilliseconds) =>
        Expect($"execution <= {maxMilliseconds:0.##} ms", result =>
            new ExpectationOutcome(result.ExecutionMs <= maxMilliseconds, $"{result.ExecutionMs:0.###} ms"));

    private BenchCase Expect(string description, Func<CaseResult, ExpectationOutcome> evaluate)
    {
        expectations.Add(new BenchExpectation(description, evaluate));
        return this;
    }
}

internal sealed record BenchExpectation(string Description, Func<CaseResult, ExpectationOutcome> Evaluate);

internal sealed record ExpectationOutcome(bool Passed, string Detail);

internal sealed record BenchVariant(string Name, string Description, string ApplySql, string RevertSql, bool AnalyzeAfterApply)
{
    public const string BaselineName = "baseline";
}

internal static class PortResult
{
    /// <summary>작업을 기다린 뒤 결과가 실패한 FluentResults면 오류 메시지를 돌려준다.</summary>
    public static async Task<string?> GetFailureAsync(Task task)
    {
        await task;
        var result = task.GetType().GetProperty("Result")?.GetValue(task);
        return result is IResultBase { IsFailed: true } failed
            ? string.Join("; ", failed.Errors.Select(error => error.Message))
            : null;
    }
}

internal static class ScenarioCatalog
{
    public static IReadOnlyList<SqlBenchScenario> All { get; } = typeof(SqlBenchScenario).Assembly.GetTypes()
        .Where(type => type is { IsAbstract: false, IsClass: true } && type.IsSubclassOf(typeof(SqlBenchScenario)))
        .Select(type => (SqlBenchScenario)Activator.CreateInstance(type)!)
        .OrderBy(scenario => scenario.Name, StringComparer.Ordinal)
        .ToArray();

    public static SqlBenchScenario Find(string name) =>
        All.FirstOrDefault(scenario => scenario.Name == name)
        ?? throw new SqlBenchException(
            $"Unknown scenario '{name}'. Available: {(All.Count == 0 ? "none" : string.Join(", ", All.Select(scenario => scenario.Name)))}.");
}
