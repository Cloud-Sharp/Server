using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Repositories.Workers;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Workers;

/// <summary>
/// worker_execution_status_t에 CLR <c>WorkerExecutionStatus</c>에 없는 라벨을 더한 전용 데이터베이스다.
/// ADD VALUE는 되돌릴 수 없으므로 이 케이스만의 데이터베이스를 만들고 끝나면 지운다.
/// </summary>
internal sealed class JobExecutionUnknownStatusDatabase : IAsyncDisposable
{
    private const string DatabaseName = "cloudsharp_job_execution_unknown_status";

    private JobExecutionUnknownStatusDatabase(
        NpgsqlConnection admin,
        ServiceProvider services,
        string connectionString)
    {
        Admin = admin;
        Services = services;
        ConnectionString = connectionString;
    }

    private NpgsqlConnection Admin { get; }
    private ServiceProvider Services { get; }

    public string ConnectionString { get; }

    public static async Task<JobExecutionUnknownStatusDatabase> CreateAsync(JobExecutionTestDatabase baseDatabase)
    {
        var admin = await baseDatabase.OpenConnectionAsync();
        await admin.ExecuteAsync($"DROP DATABASE IF EXISTS {DatabaseName} WITH (FORCE)");
        await admin.ExecuteAsync($"CREATE DATABASE {DatabaseName}");
        var connectionString = new NpgsqlConnectionStringBuilder(baseDatabase.ConnectionString)
        {
            Database = DatabaseName,
        }.ConnectionString;
        var services = JobExecutionTestDatabase.CreateServices(connectionString);
        try
        {
            await using (var schemaScope = new JobExecutionScope(services.CreateAsyncScope()))
            {
                await schemaScope.Context.Database.EnsureCreatedAsync();
            }

            await using var sql = new NpgsqlConnection(connectionString);
            await sql.OpenAsync();
            await sql.ExecuteAsync("ALTER TYPE worker_execution_status_t ADD VALUE 'UNMAPPED_STATUS'");
            return new JobExecutionUnknownStatusDatabase(admin, services, connectionString);
        }
        catch
        {
            await services.DisposeAsync();
            await admin.ExecuteAsync($"DROP DATABASE IF EXISTS {DatabaseName} WITH (FORCE)");
            await admin.DisposeAsync();
            throw;
        }
    }

    public JobExecutionScope CreateScope() => new(Services.CreateAsyncScope());

    public async Task<NpgsqlConnection> OpenConnectionAsync()
    {
        var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    public async ValueTask DisposeAsync()
    {
        await Services.DisposeAsync();
        await Admin.ExecuteAsync($"DROP DATABASE IF EXISTS {DatabaseName} WITH (FORCE)");
        await Admin.DisposeAsync();
    }
}
