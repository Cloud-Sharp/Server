using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using CloudSharp.Benchmarks.Sql.Docker;
using CloudSharp.Benchmarks.Sql.Reporting;
using CloudSharp.Benchmarks.Sql.Scenarios;
using CloudSharp.Infrastructure.Persistence.DbContext;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace CloudSharp.Benchmarks.Sql.Engine;

/// <summary>운영 코드와 같은 <c>AddPostgreSqlPersistence</c>로 포트와 DbContext를 만든다.</summary>
internal static class PersistenceServices
{
    public static ServiceProvider Build(string connectionString, Action<IServiceCollection>? configure = null)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:PostgreSql"] = connectionString })
            .Build();
        var services = new ServiceCollection();
        services.AddPostgreSqlPersistence(configuration);
        configure?.Invoke(services);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    /// <summary>EF 모델이 만드는 DDL이다. DB에 접속하지 않는다.</summary>
    public static string GenerateSchemaScript()
    {
        using var provider = Build("Host=localhost;Database=sqlbench_schema;Username=sqlbench;Password=sqlbench");
        using var scope = provider.CreateScope();
        return scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.GenerateCreateScript();
    }
}

internal sealed record ScenarioDatabase(
    string Name,
    string Fingerprint,
    bool Reused,
    double? SeedSeconds,
    string SchemaSql,
    string AdminConnectionString,
    string ControlConnectionString,
    string MeasureConnectionString);

internal sealed record DatabaseInfo(string Name, long Bytes, string? Comment);

/// <summary>
/// 시나리오마다 DB 하나를 만든다. 이름에 EF DDL·seed·매개변수·서버 설정의 지문을 넣어, 같은 입력이면 seed한 DB를 재사용하고
/// 하나라도 바뀌면 새로 만든다.
/// </summary>
internal static class ScenarioDatabases
{
    private const string FormatVersion = "sqlbench-db-v1";
    private const string ReadyPrefix = "sqlbench ready ";

    public static string ComputeFingerprint(SqlBenchScenario scenario, ScenarioParameters parameters, string schemaSql)
    {
        var text = string.Join("\n---\n",
            FormatVersion,
            DockerPostgres.ConfigHash,
            scenario.Name,
            schemaSql,
            scenario.ReadSeedSql(),
            string.Join("\n", parameters.Values.Select(pair => $"{pair.Key}={pair.Value}")));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    public static string DatabaseName(string scenarioName, string fingerprint)
    {
        var slug = scenarioName.Replace('-', '_');
        return $"sb_{(slug.Length > 40 ? slug[..40] : slug)}_{fingerprint[..10]}";
    }

    public static async Task<ScenarioDatabase> PrepareAsync(
        PostgresEndpoint endpoint,
        SqlBenchScenario scenario,
        ScenarioParameters parameters,
        bool reseed,
        TextWriter progress,
        CancellationToken cancellationToken)
    {
        var schemaSql = PersistenceServices.GenerateSchemaScript();
        var fingerprint = ComputeFingerprint(scenario, parameters, schemaSql);
        var name = DatabaseName(scenario.Name, fingerprint);
        var admin = endpoint.ConnectionString("postgres");
        var control = endpoint.ConnectionString(name);
        var measure = endpoint.ConnectionString(name, measure: true);

        var existing = (await ListAsync(endpoint, cancellationToken)).FirstOrDefault(database => database.Name == name);
        if (!reseed && existing?.Comment?.StartsWith(ReadyPrefix + fingerprint, StringComparison.Ordinal) == true)
        {
            progress.WriteLine($"[sqlbench] Reusing seeded database {name}.");
            return new ScenarioDatabase(name, fingerprint, true, null, schemaSql, admin, control, measure);
        }

        var stopwatch = Stopwatch.StartNew();
        progress.WriteLine($"[sqlbench] Creating database {name}: EF schema, then seed {scenario.SeedFile}.");
        NpgsqlConnection.ClearAllPools();
        await ExecuteAsync(admin, $"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)", cancellationToken);
        await ExecuteAsync(admin, $"CREATE DATABASE \"{name}\"", cancellationToken);
        await using (var provider = PersistenceServices.Build(control))
        {
            await using var scope = provider.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreatedAsync(cancellationToken);
        }

        await ExecuteAsync(control, "CREATE EXTENSION IF NOT EXISTS pg_stat_statements", cancellationToken);
        var seed = await DockerPostgres.PsqlAsync(
            name,
            ["-q", "-f", "-"],
            parameters.Values,
            scenario.ReadSeedSql(),
            cancellationToken: cancellationToken);
        if (!seed.Succeeded)
        {
            throw new SqlBenchException($"Seed {scenario.SeedFile} failed ({seed.Describe()}).");
        }

        progress.WriteLine($"[sqlbench] Seeded in {stopwatch.Elapsed.TotalSeconds:0.0} s. Running VACUUM (ANALYZE).");
        await ExecuteAsync(control, "VACUUM (ANALYZE)", cancellationToken);
        await EnsureVisibilityMapAsync(control, progress, cancellationToken);
        var seconds = Math.Round(stopwatch.Elapsed.TotalSeconds, 1);
        await ExecuteAsync(admin,
            $"COMMENT ON DATABASE \"{name}\" IS '{ReadyPrefix}{fingerprint} seeded_seconds={seconds:0.0}'",
            cancellationToken);
        return new ScenarioDatabase(name, fingerprint, false, seconds, schemaSql, admin, control, measure);
    }

    /// <summary>
    /// 운영 DB처럼 vacuum된 상태에서 재야 index-only scan이 heap을 읽지 않는다. visibility map이 95% 미만인 테이블이
    /// 있으면 한 번 더 VACUUM하고, 그래도 모자라면 경고한다.
    /// </summary>
    private static async Task EnsureVisibilityMapAsync(string control, TextWriter progress, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            var lagging = new List<string>();
            await using (var connection = new NpgsqlConnection(control))
            {
                await connection.OpenAsync(cancellationToken);
                await using var command = new NpgsqlCommand(
                    """
                    SELECT c.relname, c.relallvisible, c.relpages
                    FROM pg_class AS c
                    JOIN pg_namespace AS n ON n.oid = c.relnamespace
                    WHERE n.nspname = 'public' AND c.relkind = 'r' AND c.relpages > 0 AND c.relallvisible < c.relpages * 0.95
                    """,
                    connection);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    lagging.Add($"{reader.GetString(0)} {reader.GetInt32(1)}/{reader.GetInt32(2)} pages");
                }
            }

            if (lagging.Count == 0)
            {
                return;
            }

            if (attempt > 0)
            {
                progress.WriteLine($"[sqlbench] Warning: visibility map still incomplete ({string.Join(", ", lagging)}); index-only scans may read the heap.");
                return;
            }

            await ExecuteAsync(control, "VACUUM", cancellationToken);
        }
    }

    /// <summary>변형을 되돌리지 못하면 다음 실행에서 다시 seed하도록 준비 표시를 지운다.</summary>
    public static Task MarkDirtyAsync(ScenarioDatabase database, CancellationToken cancellationToken) =>
        ExecuteAsync(database.AdminConnectionString, $"COMMENT ON DATABASE \"{database.Name}\" IS NULL", cancellationToken);

    public static async Task<IReadOnlyList<DatabaseInfo>> ListAsync(PostgresEndpoint endpoint, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(endpoint.ConnectionString("postgres"));
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """
            SELECT datname, pg_database_size(oid), shobj_description(oid, 'pg_database')
            FROM pg_database
            WHERE datname LIKE 'sb\_%'
            ORDER BY datname
            """,
            connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var databases = new List<DatabaseInfo>();
        while (await reader.ReadAsync(cancellationToken))
        {
            databases.Add(new DatabaseInfo(reader.GetString(0), reader.GetInt64(1), reader.IsDBNull(2) ? null : reader.GetString(2)));
        }

        return databases;
    }

    public static Task DropAsync(PostgresEndpoint endpoint, string name, CancellationToken cancellationToken) =>
        ExecuteAsync(endpoint.ConnectionString("postgres"), $"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)", cancellationToken);

    public static bool IsReadyFor(DatabaseInfo database, string fingerprint) =>
        database.Comment?.StartsWith(ReadyPrefix + fingerprint, StringComparison.Ordinal) == true;

    internal static async Task ExecuteAsync(string connectionString, string sql, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 0 };
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}

internal static class RelationStats
{
    /// <summary>플래그 판단에 쓰는 public 테이블의 추정 행 수다.</summary>
    public static async Task<IReadOnlyDictionary<string, long>> ReadRowCountsAsync(string connectionString, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """
            SELECT c.relname, GREATEST(c.reltuples, 0)::bigint
            FROM pg_class AS c
            JOIN pg_namespace AS n ON n.oid = c.relnamespace
            WHERE n.nspname = 'public' AND c.relkind IN ('r', 'p', 'm')
            """,
            connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var rows = new Dictionary<string, long>(StringComparer.Ordinal);
        while (await reader.ReadAsync(cancellationToken))
        {
            rows[reader.GetString(0)] = reader.GetInt64(1);
        }

        return rows;
    }

    /// <summary>계획에 나온 테이블의 크기와 모든 인덱스 정의·크기다. 중복·미사용 인덱스를 찾을 때 본다.</summary>
    public static async Task<IReadOnlyList<RelationInfo>> ReadAsync(
        string connectionString,
        IReadOnlyCollection<string> relations,
        CancellationToken cancellationToken)
    {
        if (relations.Count == 0)
        {
            return [];
        }

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        var indexes = new Dictionary<string, List<IndexInfo>>(StringComparer.Ordinal);
        await using (var command = new NpgsqlCommand(
            """
            SELECT t.relname, i.relname, pg_get_indexdef(i.oid), pg_relation_size(i.oid)
            FROM pg_index AS x
            JOIN pg_class AS i ON i.oid = x.indexrelid
            JOIN pg_class AS t ON t.oid = x.indrelid
            JOIN pg_namespace AS n ON n.oid = t.relnamespace
            WHERE n.nspname = 'public' AND t.relname = ANY (@relations)
            ORDER BY t.relname, i.relname
            """,
            connection))
        {
            command.Parameters.AddWithValue("relations", relations.ToArray());
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var table = reader.GetString(0);
                if (!indexes.TryGetValue(table, out var list))
                {
                    indexes[table] = list = [];
                }

                list.Add(new IndexInfo(reader.GetString(1), reader.GetString(2), reader.GetInt64(3)));
            }
        }

        var result = new List<RelationInfo>();
        await using (var command = new NpgsqlCommand(
            """
            SELECT c.relname, GREATEST(c.reltuples, 0)::bigint, pg_relation_size(c.oid), pg_total_relation_size(c.oid)
            FROM pg_class AS c
            JOIN pg_namespace AS n ON n.oid = c.relnamespace
            WHERE n.nspname = 'public' AND c.relkind = 'r' AND c.relname = ANY (@relations)
            ORDER BY c.relname
            """,
            connection))
        {
            command.Parameters.AddWithValue("relations", relations.ToArray());
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var name = reader.GetString(0);
                result.Add(new RelationInfo(name, reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3),
                    indexes.TryGetValue(name, out var list) ? list : []));
            }
        }

        return result;
    }
}
