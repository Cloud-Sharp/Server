using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Npgsql;

namespace CloudSharp.Benchmarks.Sql.Engine;

internal sealed record LoggedStatement(
    string? Database,
    long Pid,
    double DurationMs,
    string QueryText,
    string? QueryParameters,
    long? QueryId,
    string PlanJson,
    PlanNode Plan);

/// <summary>
/// auto_explain이 jsonlog에 남긴 실제 계획을 읽는다. 측정 전 로그 파일 끝을 기억하고, 끝 표시 문장이 나타날 때까지
/// 그 뒤를 SQL(<c>pg_read_binary_file</c>)로 읽는다. EF와 Dapper, 트리거 안 문장을 구분 없이 잡는다.
/// </summary>
internal sealed partial class PlanLog(string adminConnectionString)
{
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(15);
    private string? path;
    private long offset;

    public async Task MarkAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);
        if (path is null)
        {
            await using var command = new NpgsqlCommand("SELECT pg_current_logfile('jsonlog')", connection);
            path = await command.ExecuteScalarAsync(cancellationToken) as string
                ?? throw new SqlBenchException("The server has no jsonlog file. Run `db down` so the container is recreated with sqlbench settings.");
        }

        offset = await SizeAsync(connection, path, cancellationToken);
    }

    public async Task<IReadOnlyList<LoggedStatement>> ReadUntilAsync(string terminalMarker, CancellationToken cancellationToken)
    {
        if (path is null)
        {
            throw new InvalidOperationException("MarkAsync must run before ReadUntilAsync.");
        }

        await using var connection = await OpenAsync(cancellationToken);
        var deadline = DateTime.UtcNow + WaitLimit;
        while (true)
        {
            var size = await SizeAsync(connection, path, cancellationToken);
            var text = size > offset ? await ReadAsync(connection, path, offset, size - offset, cancellationToken) : string.Empty;
            var lastNewline = text.LastIndexOf('\n');
            var statements = Parse(lastNewline >= 0 ? text[..lastNewline] : string.Empty);
            if (statements.Any(statement => statement.QueryText.Contains(terminalMarker, StringComparison.Ordinal)))
            {
                return statements;
            }

            if (DateTime.UtcNow >= deadline)
            {
                throw new SqlBenchException(
                    $"The server log did not show marker '{terminalMarker}' within {WaitLimit.TotalSeconds:0} s. Is auto_explain loaded? Try `db down` and run again.");
            }

            await Task.Delay(50, cancellationToken);
        }
    }

    private async Task<NpgsqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(adminConnectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    private static async Task<long> SizeAsync(NpgsqlConnection connection, string file, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("SELECT (pg_stat_file(@file)).size", connection);
        command.Parameters.AddWithValue("file", file);
        return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture);
    }

    private static async Task<string> ReadAsync(NpgsqlConnection connection, string file, long start, long length, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("SELECT pg_read_binary_file(@file, @start, @length)", connection);
        command.Parameters.AddWithValue("file", file);
        command.Parameters.AddWithValue("start", start);
        command.Parameters.AddWithValue("length", length);
        var bytes = await command.ExecuteScalarAsync(cancellationToken) as byte[] ?? [];
        return Encoding.UTF8.GetString(bytes);
    }

    private static List<LoggedStatement> Parse(string text)
    {
        var statements = new List<LoggedStatement>();
        foreach (var line in text.Split('\n'))
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            using var entry = JsonDocument.Parse(line);
            var root = entry.RootElement;
            if (!root.TryGetProperty("message", out var messageElement) || messageElement.GetString() is not { } message)
            {
                continue;
            }

            var match = PlanMessage().Match(message);
            if (!match.Success)
            {
                continue;
            }

            var planJson = match.Groups["json"].Value;
            using var plan = JsonDocument.Parse(planJson);
            if (!plan.RootElement.TryGetProperty("Plan", out var planNode))
            {
                continue;
            }

            statements.Add(new LoggedStatement(
                Database: root.TryGetProperty("dbname", out var database) ? database.GetString() : null,
                Pid: root.TryGetProperty("pid", out var pid) && pid.TryGetInt64(out var pidValue) ? pidValue : 0,
                DurationMs: double.Parse(match.Groups["ms"].Value, CultureInfo.InvariantCulture),
                QueryText: plan.RootElement.TryGetProperty("Query Text", out var query) ? query.GetString() ?? string.Empty : string.Empty,
                QueryParameters: plan.RootElement.TryGetProperty("Query Parameters", out var parameters) ? parameters.GetString() : null,
                QueryId: plan.RootElement.TryGetProperty("Query Identifier", out var queryId) && queryId.TryGetInt64(out var id) ? id : null,
                PlanJson: planJson,
                Plan: PlanParser.Parse(planNode)));
        }

        return statements;
    }

    [GeneratedRegex(@"^duration: (?<ms>[0-9]+(?:\.[0-9]+)?) ms\s+plan:\s*(?<json>\{[\s\S]*\})\s*$")]
    private static partial Regex PlanMessage();
}
