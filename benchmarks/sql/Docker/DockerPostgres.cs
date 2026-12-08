using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Npgsql;

namespace CloudSharp.Benchmarks.Sql.Docker;

/// <summary>
/// 측정 전용 PostgreSQL 컨테이너 하나를 관리한다. 컨테이너는 실행 사이에 남겨 두어 seed한 DB를 재사용하고,
/// <c>db down</c>으로 지운다. 모든 문장의 실제 실행 계획을 auto_explain이 jsonlog로 남기도록 시작한다.
/// </summary>
internal static class DockerPostgres
{
    public const string ContainerName = "cloudsharp-sqlbench";
    public const string User = "postgres";
    public const string Password = "sqlbench";
    private const string ConfigLabel = "cloudsharp.sqlbench.config";

    /// <summary>
    /// 버리는 DB라서 fsync·full_page_writes를 끄고 seed를 빠르게 한다. synchronous_commit은 켜 둔다. 비동기 커밋 직후에는
    /// VACUUM이 visibility map을 채우지 못해 index-only scan이 heap을 읽는 것처럼 측정된다. 계획에 영향을 주는 work_mem 등은
    /// 기본값을 두고, jit는 작은 쿼리의 시간을 흔들어서 끈다.
    /// </summary>
    public static readonly IReadOnlyList<KeyValuePair<string, string>> ServerSettings =
    [
        new("shared_preload_libraries", "auto_explain,pg_stat_statements"),
        new("pg_stat_statements.track_planning", "on"),
        new("pg_stat_statements.max", "10000"),
        new("logging_collector", "on"),
        new("log_destination", "jsonlog"),
        new("log_directory", "log"),
        new("log_filename", "sqlbench"),
        new("log_rotation_age", "0"),
        new("log_rotation_size", "0"),
        new("shared_buffers", "256MB"),
        new("track_io_timing", "on"),
        new("jit", "off"),
        new("fsync", "off"),
        new("full_page_writes", "off"),
        new("max_wal_size", "4GB"),
    ];

    public static string Image =>
        Environment.GetEnvironmentVariable("SQLBENCH_IMAGE") is { Length: > 0 } image ? image : "postgres:17-alpine";

    /// <summary>이미지와 서버 설정이 바뀌면 컨테이너와 그 안의 DB를 새로 만든다.</summary>
    public static string ConfigHash
    {
        get
        {
            var text = Image + "\n" + string.Join("\n", ServerSettings.Select(setting => $"{setting.Key}={setting.Value}"));
            return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..12];
        }
    }

    public static async Task EnsureDockerAvailableAsync(CancellationToken cancellationToken)
    {
        var result = await DockerAsync(["version", "--format", "{{.Server.Version}}"], cancellationToken: cancellationToken);
        if (!result.Succeeded)
        {
            throw new SqlBenchException($"Docker is required and its daemon must be running ({result.Describe()}).");
        }
    }

    public static async Task<ContainerState?> InspectAsync(CancellationToken cancellationToken)
    {
        var result = await DockerAsync(
            ["inspect", "--format", "{{.State.Running}}|{{index .Config.Labels \"" + ConfigLabel + "\"}}|{{.Config.Image}}", ContainerName],
            cancellationToken: cancellationToken);
        if (!result.Succeeded)
        {
            return null;
        }

        var parts = result.StandardOutput.Trim().Split('|');
        return new ContainerState(
            Running: parts[0] == "true",
            ConfigHash: parts.Length > 1 ? parts[1] : string.Empty,
            Image: parts.Length > 2 ? parts[2] : string.Empty);
    }

    public static async Task<PostgresEndpoint> EnsureRunningAsync(TextWriter progress, CancellationToken cancellationToken)
    {
        await EnsureDockerAvailableAsync(cancellationToken);
        var state = await InspectAsync(cancellationToken);
        if (state is not null && state.ConfigHash != ConfigHash)
        {
            progress.WriteLine($"[sqlbench] Recreating container {ContainerName}: its image or settings changed.");
            await RemoveAsync(cancellationToken);
            state = null;
        }

        if (state is null)
        {
            progress.WriteLine($"[sqlbench] Starting container {ContainerName} ({Image}).");
            var arguments = new List<string>
            {
                "run", "-d", "--name", ContainerName,
                "--label", "cloudsharp.sqlbench=1",
                "--label", $"{ConfigLabel}={ConfigHash}",
                "-e", $"POSTGRES_PASSWORD={Password}",
                "-p", "127.0.0.1::5432",
                Image,
            };
            foreach (var setting in ServerSettings)
            {
                arguments.Add("-c");
                arguments.Add($"{setting.Key}={setting.Value}");
            }

            var run = await DockerAsync(arguments, cancellationToken: cancellationToken);
            if (!run.Succeeded)
            {
                throw new SqlBenchException($"Could not start {ContainerName} ({run.Describe()}).");
            }
        }
        else if (!state.Running)
        {
            progress.WriteLine($"[sqlbench] Starting stopped container {ContainerName}.");
            var start = await DockerAsync(["start", ContainerName], cancellationToken: cancellationToken);
            if (!start.Succeeded)
            {
                throw new SqlBenchException($"Could not start {ContainerName} ({start.Describe()}).");
            }
        }

        var endpoint = new PostgresEndpoint("127.0.0.1", await GetPortAsync(cancellationToken));
        await WaitUntilReadyAsync(endpoint, cancellationToken);
        return endpoint;
    }

    /// <summary>
    /// 이미지의 초기화 단계는 TCP를 열지 않으므로 컨테이너 안에서 TCP로 확인한 뒤 호스트에서 실제로 접속한다.
    /// </summary>
    private static async Task WaitUntilReadyAsync(PostgresEndpoint endpoint, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow.AddSeconds(120);
        while (true)
        {
            var ready = await DockerAsync(
                ["exec", ContainerName, "pg_isready", "-h", "127.0.0.1", "-U", User],
                cancellationToken: cancellationToken);
            if (ready.Succeeded)
            {
                try
                {
                    await using var connection = new NpgsqlConnection(endpoint.ConnectionString("postgres"));
                    await connection.OpenAsync(cancellationToken);
                    return;
                }
                catch (NpgsqlException) when (DateTime.UtcNow < deadline)
                {
                }
            }

            if (DateTime.UtcNow >= deadline)
            {
                throw new SqlBenchException($"{ContainerName} did not accept connections within 120 s ({ready.Describe()}).");
            }

            await Task.Delay(500, cancellationToken);
        }
    }

    private static async Task<int> GetPortAsync(CancellationToken cancellationToken)
    {
        var result = await DockerAsync(["port", ContainerName, "5432/tcp"], cancellationToken: cancellationToken);
        var line = result.StandardOutput
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault(value => value.StartsWith("127.0.0.1:", StringComparison.Ordinal))
            ?? result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        var separator = line?.LastIndexOf(':') ?? -1;
        if (!result.Succeeded || line is null || separator < 0
            || !int.TryParse(line[(separator + 1)..].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var port))
        {
            throw new SqlBenchException($"Could not read the published port of {ContainerName} ({result.Describe()}).");
        }

        return port;
    }

    public static async Task RemoveAsync(CancellationToken cancellationToken)
    {
        var result = await DockerAsync(["rm", "-f", "-v", ContainerName], cancellationToken: cancellationToken);
        if (!result.Succeeded && !result.StandardError.Contains("No such container", StringComparison.OrdinalIgnoreCase))
        {
            throw new SqlBenchException($"Could not remove {ContainerName} ({result.Describe()}).");
        }
    }

    /// <summary>컨테이너 안의 psql을 실행한다. 출력은 사람이 읽는 형식이며 오류에서 즉시 멈춘다.</summary>
    public static Task<ProcessResult> PsqlAsync(
        string database,
        IEnumerable<string> psqlArguments,
        IReadOnlyDictionary<string, string>? variables = null,
        string? standardInput = null,
        bool streamToConsole = false,
        CancellationToken cancellationToken = default)
    {
        var arguments = new List<string> { "exec" };
        if (standardInput is not null)
        {
            arguments.Add("-i");
        }

        arguments.AddRange([ContainerName, "psql", "-X", "-v", "ON_ERROR_STOP=1", "-P", "pager=off", "-U", User, "-d", database]);
        foreach (var variable in variables ?? new Dictionary<string, string>())
        {
            arguments.Add("-v");
            arguments.Add($"{variable.Key}={variable.Value}");
        }

        arguments.AddRange(psqlArguments);
        return DockerAsync(arguments, standardInput, streamToConsole, cancellationToken);
    }

    private static Task<ProcessResult> DockerAsync(
        IEnumerable<string> arguments,
        string? standardInput = null,
        bool streamToConsole = false,
        CancellationToken cancellationToken = default) =>
        ProcessRunner.RunAsync("docker", arguments, standardInput, streamToConsole, cancellationToken);
}

internal sealed record ContainerState(bool Running, string ConfigHash, string Image);

internal sealed record PostgresEndpoint(string Host, int Port)
{
    /// <summary>
    /// 측정 연결은 모든 문장의 실제 계획과 파라미터를 auto_explain으로 남긴다. verbose는 pg_stat_statements와 잇는
    /// Query Identifier를 넣는다. 관리 연결에서는 남기지 않는다.
    /// </summary>
    private const string MeasureOptions =
        "-c auto_explain.log_min_duration=0 -c auto_explain.log_analyze=on -c auto_explain.log_buffers=on " +
        "-c auto_explain.log_timing=on -c auto_explain.log_triggers=on -c auto_explain.log_nested_statements=on " +
        "-c auto_explain.log_verbose=on -c auto_explain.log_format=json -c auto_explain.log_parameter_max_length=-1";

    public string ConnectionString(string database, bool measure = false)
    {
        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = Host,
            Port = Port,
            Database = database,
            Username = DockerPostgres.User,
            Password = DockerPostgres.Password,
            ApplicationName = measure ? "sqlbench-measure" : "sqlbench",
            IncludeErrorDetail = true,
            CommandTimeout = 600,
        };
        if (measure)
        {
            builder.Options = MeasureOptions;
        }

        return builder.ConnectionString;
    }
}
