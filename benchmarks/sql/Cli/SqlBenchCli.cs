using System.Globalization;
using System.Text;
using CloudSharp.Benchmarks.Sql.Docker;
using CloudSharp.Benchmarks.Sql.Engine;
using CloudSharp.Benchmarks.Sql.Reporting;
using CloudSharp.Benchmarks.Sql.Scenarios;

namespace CloudSharp.Benchmarks.Sql.Cli;

/// <summary>
/// 하네스가 쓰기 쉽도록 대화형 입력이 없고, 진행 상황은 stderr, 결과 요약(Markdown)은 stdout에 쓴다.
/// 종료 코드: 0 성공, 1 오류, 2 기대 조건 실패.
/// </summary>
internal static class SqlBenchCli
{
    private const string Help = """
        sqlbench: measure the SQL that CloudSharp repositories send, on a seeded PostgreSQL in Docker.

        usage: dotnet run --project benchmarks/sql -- <command> [options]

        commands
          list                              scenarios with their cases, variants and parameters
          run <scenario> [options]          seed (or reuse) the scenario database and measure its cases
            --case <text>                   only cases whose id contains <text> (repeatable)
            --variant <name>                also measure this variant against the baseline (repeatable)
            --all-variants                  measure every variant
            --runs <n>                      measured runs per case (default 5)
            --warmup <n>                    discarded runs per case (default 1)
            --param <name=value>            override a scenario parameter (repeatable; changes the database)
            --reseed                        rebuild the scenario database even when it is reusable
            --out <dir>                     report directory (default artifacts/sqlbench/<scenario>/<utc time>)
          compare <scenario>                compare the two latest runs of a scenario
          compare <before> <after>          compare two report directories or report.json files
          sql <scenario> [options]          run psql on the scenario database (prepared on demand)
            -c, --command <sql>             SQL or psql meta-command (repeatable)
            -f, --file <path>               SQL file
            --param <name=value>            same parameters as run
          schema [--out <file>]             print the DDL that the EF model creates
          db status | down | prune          container and database state, remove the container, drop stale databases

        exit codes: 0 ok, 1 error, 2 an expectation failed
        """;

    public static async Task<int> RunAsync(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        using var cancellation = new CancellationTokenSource();
        Console.CancelKeyPress += (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cancellation.Cancel();
        };

        try
        {
            if (args.Length == 0 || args[0] is "help" or "--help" or "-h")
            {
                Console.Out.WriteLine(Help);
                return 0;
            }

            var rest = args.Skip(1).ToArray();
            return args[0] switch
            {
                "list" => List(),
                "run" => await RunScenarioAsync(rest, cancellation.Token),
                "compare" => Compare(rest),
                "sql" => await SqlAsync(rest, cancellation.Token),
                "schema" => Schema(rest),
                "db" => await DbAsync(rest, cancellation.Token),
                _ => throw new SqlBenchException($"Unknown command '{args[0]}'. Run with --help."),
            };
        }
        catch (SqlBenchException exception)
        {
            Console.Error.WriteLine($"error: {exception.Message}");
            return 1;
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("cancelled");
            return 1;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"error: {exception}");
            return 1;
        }
    }

    private static int List()
    {
        var text = new StringBuilder();
        foreach (var scenario in ScenarioCatalog.All)
        {
            var parameters = new ScenarioParameters(scenario.DefaultParameters, new Dictionary<string, string>());
            var builder = scenario.Build(parameters);
            text.AppendLine(CultureInfo.InvariantCulture, $"## {scenario.Name}");
            text.AppendLine(scenario.Description);
            text.AppendLine(CultureInfo.InvariantCulture, $"- seed: {scenario.SeedFile}");
            text.AppendLine(CultureInfo.InvariantCulture,
                $"- parameters: {(parameters.Values.Count == 0 ? "none" : string.Join(", ", parameters.Values.Select(pair => $"{pair.Key}={pair.Value}")))}");
            text.AppendLine("- cases:");
            foreach (var benchCase in builder.Cases)
            {
                var expectations = benchCase.Expectations.Count == 0
                    ? string.Empty
                    : $" [expects: {string.Join("; ", benchCase.Expectations.Select(expectation => expectation.Description))}]";
                text.AppendLine(CultureInfo.InvariantCulture, $"  - {benchCase.Id} ({benchCase.Kind.ToString().ToLowerInvariant()}): {benchCase.Title}{expectations}");
            }

            text.AppendLine("- variants:");
            text.AppendLine(builder.Variants.Count == 0
                ? "  - none"
                : string.Join(Environment.NewLine, builder.Variants.Select(variant => $"  - {variant.Name}: {variant.Description}")));
            text.AppendLine();
        }

        Console.Out.Write(text.ToString());
        return 0;
    }

    private static async Task<int> RunScenarioAsync(string[] args, CancellationToken cancellationToken)
    {
        var options = Arguments.Parse(args,
            valueOptions: ["--case", "--variant", "--runs", "--warmup", "--param", "--out"],
            flagOptions: ["--all-variants", "--reseed"]);
        var scenario = ScenarioCatalog.Find(options.SinglePositional("scenario"));
        var parameters = new ScenarioParameters(scenario.DefaultParameters, options.Parameters());
        var builder = scenario.Build(parameters);

        var casePatterns = options.Values("--case");
        var cases = casePatterns.Count == 0
            ? builder.Cases
            : builder.Cases.Where(benchCase => casePatterns.Any(pattern => benchCase.Id.Contains(pattern, StringComparison.OrdinalIgnoreCase))).ToArray();
        if (cases.Count == 0)
        {
            throw new SqlBenchException($"No case matches {string.Join(", ", casePatterns)}. Cases: {string.Join(", ", builder.Cases.Select(benchCase => benchCase.Id))}.");
        }

        var variantNames = options.Values("--variant");
        var variants = options.Flag("--all-variants")
            ? builder.Variants
            : variantNames.Select(name => builder.Variants.FirstOrDefault(variant => variant.Name == name)
                ?? throw new SqlBenchException($"Unknown variant '{name}'. Variants: {string.Join(", ", builder.Variants.Select(variant => variant.Name))}.")).ToArray();
        var runs = options.Int("--runs", 5, minimum: 1);
        var warmup = options.Int("--warmup", 1, minimum: 0);

        var endpoint = await DockerPostgres.EnsureRunningAsync(Console.Error, cancellationToken);
        var database = await ScenarioDatabases.PrepareAsync(endpoint, scenario, parameters, options.Flag("--reseed"), Console.Error, cancellationToken);
        var report = await new BenchRunner(database, scenario, Console.Error).RunAsync(parameters, cases, variants, runs, warmup, cancellationToken);

        var outputDirectory = options.Value("--out") is { } output ? Path.GetFullPath(output) : ArtifactPaths.NewRunDirectory(scenario.Name);
        var summary = MarkdownSummary.Render(report, outputDirectory);
        ReportWriter.Write(report, database.SchemaSql, summary, outputDirectory);
        Console.Out.Write(summary);
        return report.HasFailedExpectations ? 2 : report.HasErrors ? 1 : 0;
    }

    private static int Compare(string[] args)
    {
        var options = Arguments.Parse(args, valueOptions: [], flagOptions: []);
        var (before, after) = options.Positionals.Count switch
        {
            1 => ReportComparer.LatestTwo(options.Positionals[0]),
            2 => (options.Positionals[0], options.Positionals[1]),
            _ => throw new SqlBenchException("compare takes a scenario name or two report paths."),
        };
        Console.Out.Write(ReportComparer.Compare(before, after));
        return 0;
    }

    private static async Task<int> SqlAsync(string[] args, CancellationToken cancellationToken)
    {
        var options = Arguments.Parse(args, valueOptions: ["--command", "--file", "--param"], flagOptions: []);
        var scenario = ScenarioCatalog.Find(options.SinglePositional("scenario"));
        var parameters = new ScenarioParameters(scenario.DefaultParameters, options.Parameters());
        var commands = options.Values("--command");
        var file = options.Value("--file");
        if (commands.Count == 0 && file is null)
        {
            throw new SqlBenchException("sql needs --command <sql> or --file <path>.");
        }

        var endpoint = await DockerPostgres.EnsureRunningAsync(Console.Error, cancellationToken);
        var database = await ScenarioDatabases.PrepareAsync(endpoint, scenario, parameters, reseed: false, Console.Error, cancellationToken);
        var psqlArguments = new List<string>();
        foreach (var command in commands)
        {
            psqlArguments.Add("-c");
            psqlArguments.Add(command);
        }

        string? standardInput = null;
        if (file is not null)
        {
            standardInput = File.Exists(file) ? await File.ReadAllTextAsync(file, cancellationToken) : throw new SqlBenchException($"File {file} was not found.");
            psqlArguments.AddRange(["-f", "-"]);
        }

        Console.Error.WriteLine($"[sqlbench] psql on {database.Name}");
        var result = await DockerPostgres.PsqlAsync(database.Name, psqlArguments, standardInput: standardInput, streamToConsole: true, cancellationToken: cancellationToken);
        return result.Succeeded ? 0 : 1;
    }

    private static int Schema(string[] args)
    {
        var options = Arguments.Parse(args, valueOptions: ["--out"], flagOptions: []);
        var script = PersistenceServices.GenerateSchemaScript();
        if (options.Value("--out") is { } output)
        {
            File.WriteAllText(output, script);
            Console.Error.WriteLine($"[sqlbench] wrote {output}");
        }
        else
        {
            Console.Out.Write(script);
        }

        return 0;
    }

    private static async Task<int> DbAsync(string[] args, CancellationToken cancellationToken)
    {
        var options = Arguments.Parse(args, valueOptions: [], flagOptions: []);
        switch (options.SinglePositional("status|down|prune"))
        {
            case "down":
                await DockerPostgres.EnsureDockerAvailableAsync(cancellationToken);
                await DockerPostgres.RemoveAsync(cancellationToken);
                Console.Out.WriteLine($"Removed container {DockerPostgres.ContainerName} and its databases.");
                return 0;
            case "status":
                return await StatusAsync(cancellationToken);
            case "prune":
                return await PruneAsync(cancellationToken);
            default:
                throw new SqlBenchException("db takes status, down or prune.");
        }
    }

    private static async Task<int> StatusAsync(CancellationToken cancellationToken)
    {
        await DockerPostgres.EnsureDockerAvailableAsync(cancellationToken);
        var state = await DockerPostgres.InspectAsync(cancellationToken);
        if (state is null)
        {
            Console.Out.WriteLine($"Container {DockerPostgres.ContainerName} does not exist. `run` creates it.");
            return 0;
        }

        Console.Out.WriteLine(
            $"Container {DockerPostgres.ContainerName}: {(state.Running ? "running" : "stopped")}, image {state.Image}, settings {(state.ConfigHash == DockerPostgres.ConfigHash ? "current" : "outdated (recreated on next run)")}");
        if (!state.Running)
        {
            return 0;
        }

        var endpoint = await DockerPostgres.EnsureRunningAsync(Console.Error, cancellationToken);
        Console.Out.WriteLine($"Endpoint {endpoint.Host}:{endpoint.Port}, user {DockerPostgres.User}, password {DockerPostgres.Password}");
        foreach (var database in await ScenarioDatabases.ListAsync(endpoint, cancellationToken))
        {
            Console.Out.WriteLine($"- {database.Name}: {database.Bytes / (1024.0 * 1024.0):0.0} MB, {database.Comment ?? "not ready"}");
        }

        return 0;
    }

    /// <summary>현재 기본 매개변수와 EF DDL의 지문에 맞지 않는 시나리오 DB를 지운다.</summary>
    private static async Task<int> PruneAsync(CancellationToken cancellationToken)
    {
        var endpoint = await DockerPostgres.EnsureRunningAsync(Console.Error, cancellationToken);
        var schemaSql = PersistenceServices.GenerateSchemaScript();
        var current = ScenarioCatalog.All
            .Select(scenario => ScenarioDatabases.DatabaseName(scenario.Name, ScenarioDatabases.ComputeFingerprint(
                scenario, new ScenarioParameters(scenario.DefaultParameters, new Dictionary<string, string>()), schemaSql)))
            .ToHashSet(StringComparer.Ordinal);
        var dropped = 0;
        foreach (var database in await ScenarioDatabases.ListAsync(endpoint, cancellationToken))
        {
            if (current.Contains(database.Name))
            {
                continue;
            }

            await ScenarioDatabases.DropAsync(endpoint, database.Name, cancellationToken);
            Console.Out.WriteLine($"Dropped {database.Name}");
            dropped++;
        }

        Console.Out.WriteLine($"{dropped} database(s) dropped; current databases kept.");
        return 0;
    }
}

internal sealed class Arguments
{
    private static readonly Dictionary<string, string> Aliases = new(StringComparer.Ordinal)
    {
        ["-c"] = "--command",
        ["-f"] = "--file",
    };

    private readonly Dictionary<string, List<string>> values = new(StringComparer.Ordinal);
    private readonly HashSet<string> flags = new(StringComparer.Ordinal);

    public List<string> Positionals { get; } = [];

    public static Arguments Parse(IReadOnlyList<string> args, IReadOnlyCollection<string> valueOptions, IReadOnlyCollection<string> flagOptions)
    {
        var parsed = new Arguments();
        for (var index = 0; index < args.Count; index++)
        {
            var argument = args[index];
            if (!argument.StartsWith('-') || argument == "-")
            {
                parsed.Positionals.Add(argument);
                continue;
            }

            var name = argument;
            string? inlineValue = null;
            var equals = argument.IndexOf('=', StringComparison.Ordinal);
            if (argument.StartsWith("--", StringComparison.Ordinal) && equals > 0)
            {
                name = argument[..equals];
                inlineValue = argument[(equals + 1)..];
            }

            name = Aliases.GetValueOrDefault(name, name);
            if (flagOptions.Contains(name))
            {
                parsed.flags.Add(name);
            }
            else if (valueOptions.Contains(name))
            {
                var value = inlineValue ?? (index + 1 < args.Count ? args[++index] : throw new SqlBenchException($"Option {name} needs a value."));
                if (!parsed.values.TryGetValue(name, out var list))
                {
                    parsed.values[name] = list = [];
                }

                list.Add(value);
            }
            else
            {
                throw new SqlBenchException($"Unknown option {argument}. Run with --help.");
            }
        }

        return parsed;
    }

    public IReadOnlyList<string> Values(string name) => values.TryGetValue(name, out var list) ? list : [];

    public string? Value(string name) => Values(name) is { Count: > 0 } list ? list[^1] : null;

    public bool Flag(string name) => flags.Contains(name);

    public int Int(string name, int defaultValue, int minimum) =>
        Value(name) is not { } text
            ? defaultValue
            : int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value >= minimum
                ? value
                : throw new SqlBenchException($"{name} must be an integer >= {minimum}.");

    public string SinglePositional(string description) =>
        Positionals.Count == 1 ? Positionals[0] : throw new SqlBenchException($"Expected one argument: <{description}>.");

    public IReadOnlyDictionary<string, string> Parameters()
    {
        var parameters = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in Values("--param"))
        {
            var equals = pair.IndexOf('=', StringComparison.Ordinal);
            if (equals <= 0)
            {
                throw new SqlBenchException($"--param expects name=value, got '{pair}'.");
            }

            parameters[pair[..equals]] = pair[(equals + 1)..];
        }

        return parameters;
    }
}
