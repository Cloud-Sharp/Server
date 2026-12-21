using Npgsql;
using NUnit.Framework;
using Testcontainers.PostgreSql;

namespace CloudSharp.Infrastructure.Tests.Persistence;

/// <summary>
/// Repositories와 Entities의 TagEntityPersistenceTests가 같은 DB 도우미를 사용한다.
/// 해당 도우미가 처음 DB를 요청할 때만 서버를 시작하고 Persistence 테스트 종료 시 정리한다.
/// </summary>
[SetUpFixture]
public sealed class RepositoryPostgres
{
    private const string LocalConnectionVariable = "CLOUDSHARP_REPOSITORY_TEST_POSTGRES";
    private static Lazy<Task<string>> server = null!;
    private PostgreSqlContainer? container;

    [OneTimeSetUp]
    public void SetUp() => server = new Lazy<Task<string>>(StartAsync);

    internal static Task<string> GetAdminConnectionStringAsync() => server.Value;

    private async Task<string> StartAsync()
    {
        var local = GetLocalConnectionString(
            Environment.GetEnvironmentVariable(LocalConnectionVariable),
            Environment.GetEnvironmentVariable("CI"),
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS"));
        if (local is not null)
        {
            return local;
        }

        container = new PostgreSqlBuilder()
            .WithImage("postgres:17-alpine")
            .Build();
        await container.StartAsync();
        return container.GetConnectionString();
    }

    internal static string? GetLocalConnectionString(string? value, string? ci, string? githubActions)
    {
        if (IsEnabled(ci) || IsEnabled(githubActions) || string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var connection = new NpgsqlConnectionStringBuilder(value);
        if (connection.Host is not ("127.0.0.1" or "::1") &&
            !string.Equals(connection.Host, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"{LocalConnectionVariable} must use a local test server on loopback.");
        }

        connection.Database ??= "postgres";
        return connection.ConnectionString;

        static bool IsEnabled(string? flag) =>
            flag == "1" || string.Equals(flag, "true", StringComparison.OrdinalIgnoreCase);
    }

    [OneTimeTearDown]
    public async Task TearDownAsync()
    {
        if (container is not null)
        {
            await container.DisposeAsync();
        }
    }
}
