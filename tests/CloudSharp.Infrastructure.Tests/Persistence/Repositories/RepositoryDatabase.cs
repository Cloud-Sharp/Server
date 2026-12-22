using Dapper;
using Npgsql;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories;

/// <summary>테스트 실행과 생성 순번으로 이름을 정한다. 삭제 권한은 생성에 성공한 인스턴스만 갖는다.</summary>
internal sealed class RepositoryDatabase : IAsyncDisposable
{
    private static readonly string RunId = Guid.NewGuid().ToString("N");
    private static int sequence;

    private readonly string adminConnectionString;
    private readonly string name = $"cs_repo_{RunId}_{Interlocked.Increment(ref sequence)}";
    private bool disposed;

    private RepositoryDatabase(string adminConnectionString, string purpose)
    {
        this.adminConnectionString = adminConnectionString;
        ConnectionString = new NpgsqlConnectionStringBuilder(adminConnectionString)
        {
            Database = name,
            ApplicationName = purpose,
        }.ConnectionString;
    }

    public string ConnectionString { get; }

    public static async Task<RepositoryDatabase> CreateAsync(string purpose)
    {
        var adminConnectionString = await RepositoryPostgres.GetAdminConnectionStringAsync();
        var database = new RepositoryDatabase(adminConnectionString, purpose);
        await using var admin = new NpgsqlConnection(adminConnectionString);
        await admin.OpenAsync();
        await admin.ExecuteAsync($"CREATE DATABASE {database.name}");
        return database;
    }

    /// <summary>실패 경로를 재현할 때 다른 DB나 다른 사용자의 세션을 종료하지 않는다.</summary>
    public static Task<bool> TerminateSessionAsync(NpgsqlConnection observer, int backendPid) =>
        observer.QuerySingleOrDefaultAsync<bool>("""
            SELECT pg_terminate_backend(pid)
            FROM pg_stat_activity
            WHERE pid = @Pid AND pid <> pg_backend_pid()
              AND datname = current_database() AND usename = current_user
              AND application_name = current_setting('application_name')
            """, new { Pid = backendPid });

    public async ValueTask DisposeAsync()
    {
        if (disposed)
        {
            return;
        }

        await using var connection = new NpgsqlConnection(ConnectionString);
        NpgsqlConnection.ClearPool(connection);

        // EF가 별도 풀에 보관 중인 연결도 이 DB에 한해 닫는다.
        await using var admin = new NpgsqlConnection(adminConnectionString);
        await admin.OpenAsync();
        await admin.ExecuteAsync($"DROP DATABASE {name} WITH (FORCE)");
        disposed = true;
    }
}
