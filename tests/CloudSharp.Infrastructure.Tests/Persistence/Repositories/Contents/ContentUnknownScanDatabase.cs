using CloudSharp.Infrastructure.Persistence.DbContext;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Contents;

/// <summary>
/// file_scan_status_t에 CLR <c>FileScanStatus</c>에 없는 라벨을 더한 전용 데이터베이스다. ADD VALUE는
/// 되돌릴 수 없으므로 이 케이스만의 데이터베이스를 만들고 끝나면 지운다. RP-29 unknown-enum 선례를 따른다.
/// </summary>
internal sealed class ContentUnknownScanDatabase : IAsyncDisposable
{
    private const string DatabaseName = "cloudsharp_content_unknown_scan";

    private ContentUnknownScanDatabase(
        NpgsqlConnection admin,
        ServiceProvider services,
        string connectionString,
        long spaceId,
        long mountId)
    {
        Admin = admin;
        Services = services;
        ConnectionString = connectionString;
        SpaceId = spaceId;
        MountId = mountId;
    }

    private NpgsqlConnection Admin { get; }
    private ServiceProvider Services { get; }

    public string ConnectionString { get; }

    public long SpaceId { get; }

    public long MountId { get; }

    public static async Task<ContentUnknownScanDatabase> CreateAsync(FolderRepositoryTestDatabase baseDatabase)
    {
        var admin = await baseDatabase.OpenConnectionAsync();
        await admin.ExecuteAsync($"CREATE DATABASE {DatabaseName}");
        var connectionString = new NpgsqlConnectionStringBuilder(baseDatabase.ConnectionString)
        {
            Database = DatabaseName,
        }.ConnectionString;
        var services = FolderRepositoryTestDatabase.CreateServices(connectionString);
        try
        {
            await using (var schemaScope = new FolderRepositoryScope(services.CreateAsyncScope()))
            {
                await schemaScope.Context.Database.EnsureCreatedAsync();
            }

            await using var sql = new NpgsqlConnection(connectionString);
            await sql.OpenAsync();
            await sql.ExecuteAsync("ALTER TYPE file_scan_status_t ADD VALUE 'UNMAPPED_SCAN'");
            await sql.ExecuteAsync("""
                INSERT INTO users (id, public_id, email, normalized_email, password_hash, created_at, updated_at)
                VALUES (1, gen_random_uuid(), 'unknown-scan@example.com', 'UNKNOWN-SCAN@EXAMPLE.COM', 'test-hash', @Now, @Now);

                INSERT INTO spaces (id, public_id, owner_user_id, name, created_at, updated_at)
                VALUES (1, gen_random_uuid(), 1, 'Unknown scan space', @Now, @Now);

                INSERT INTO mounts (id, public_id, space_id, name, visibility, created_at, updated_at)
                VALUES (1, gen_random_uuid(), 1, 'Mount M', 'PRIVATE', @Now, @Now);
                """, new { Now = FolderRepositoryTestDatabase.CreatedAt });

            return new ContentUnknownScanDatabase(admin, services, connectionString, 1, 1);
        }
        catch
        {
            await services.DisposeAsync();
            await admin.ExecuteAsync($"DROP DATABASE IF EXISTS {DatabaseName} WITH (FORCE)");
            await admin.DisposeAsync();
            throw;
        }
    }

    public FolderRepositoryScope CreateScope() => new(Services.CreateAsyncScope());

    public async Task<NpgsqlConnection> OpenConnectionAsync()
    {
        var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    public async ValueTask DisposeAsync()
    {
        await Services.DisposeAsync();
        await Admin.ExecuteAsync($"DROP DATABASE {DatabaseName} WITH (FORCE)");
        await Admin.DisposeAsync();
    }
}
