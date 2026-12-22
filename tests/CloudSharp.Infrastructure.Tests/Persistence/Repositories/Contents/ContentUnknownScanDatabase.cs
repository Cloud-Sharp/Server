using Dapper;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Contents;

/// <summary>되돌릴 수 없는 enum 변경은 이 케이스의 전용 DB에만 적용한다.</summary>
internal static class ContentUnknownScanDatabase
{
    public static async Task<FolderRepositoryTestDatabase> CreateAsync()
    {
        var database = new FolderRepositoryTestDatabase("cloudsharp_content_unknown_scan");
        try
        {
            await database.StartAsync();
            await database.ResetAsync();
            await using var sql = await database.OpenConnectionAsync();
            await sql.ExecuteAsync("ALTER TYPE file_scan_status_t ADD VALUE 'UNMAPPED_SCAN'");
            return database;
        }
        catch
        {
            await database.DisposeAsync();
            throw;
        }
    }
}
