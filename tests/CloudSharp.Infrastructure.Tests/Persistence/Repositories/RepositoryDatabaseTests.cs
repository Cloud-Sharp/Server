using Dapper;
using Npgsql;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories;

[TestFixture]
[NonParallelizable]
public sealed class RepositoryDatabaseTests
{
    [TestCase(null, null, null)]
    [TestCase("  ", null, null)]
    [TestCase("invalid", "true", null)]
    [TestCase("invalid", null, "TRUE")]
    [TestCase("invalid", "1", "false")]
    public void GetLocalConnectionString_DefaultOrCi_ShouldUseTestcontainers(
        string? value, string? ci, string? githubActions)
    {
        Assert.That(RepositoryPostgres.GetLocalConnectionString(value, ci, githubActions), Is.Null);
    }

    [TestCase("localhost")]
    [TestCase("127.0.0.1")]
    [TestCase("::1")]
    public void GetLocalConnectionString_OptIn_ShouldUseLoopbackServer(string host)
    {
        var value = RepositoryPostgres.GetLocalConnectionString($"Host={host};Port=55432", "false", null);
        var settings = new NpgsqlConnectionStringBuilder(value);
        Assert.Multiple(() =>
        {
            Assert.That(settings.Host, Is.EqualTo(host));
            Assert.That(settings.Port, Is.EqualTo(55432));
            Assert.That(settings.Database, Is.EqualTo("postgres"));
        });
    }

    [TestCase("Host=db.example.invalid")]
    [TestCase("Host=localhost,db.example.invalid")]
    [TestCase("Database=postgres")]
    public void GetLocalConnectionString_NonLocalOrMissingHost_ShouldFail(string value)
    {
        Assert.Throws<InvalidOperationException>(() => RepositoryPostgres.GetLocalConnectionString(value, null, null));
    }

    [Test]
    [Category("Integration")]
    public async Task CreateAsync_SamePurpose_ShouldIsolateDataLocksAndCleanup()
    {
        const string purpose = "cloudsharp_isolation_test";
        const string seed = "CREATE TABLE probe (id int PRIMARY KEY); INSERT INTO probe VALUES (1)";
        const string tryLock = "SELECT pg_try_advisory_xact_lock(42)";
        const string exists = "SELECT EXISTS (SELECT 1 FROM pg_database WHERE datname = @Name)";

        await using var first = await RepositoryDatabase.CreateAsync(purpose);
        await using var a = new NpgsqlConnection(first.ConnectionString);
        await a.OpenAsync();
        await a.ExecuteAsync(seed);
        await using var tx = await a.BeginTransactionAsync();
        Assert.That(await a.QuerySingleAsync<bool>(tryLock, transaction: tx), Is.True);

        string secondName;
        await using (var second = await RepositoryDatabase.CreateAsync(purpose))
        {
            await using var b = new NpgsqlConnection(second.ConnectionString);
            await b.OpenAsync();
            secondName = b.Database;
            Assert.That(secondName, Is.Not.EqualTo(a.Database));
            Assert.That(await a.QuerySingleAsync<bool>(exists, new { Name = secondName }, tx), Is.True);

            await b.ExecuteAsync(seed);
            await b.ExecuteAsync("TRUNCATE probe");
            Assert.That(await b.QuerySingleAsync<bool>(tryLock), Is.True);
            Assert.That(await RepositoryDatabase.TerminateSessionAsync(a, b.ProcessID), Is.False);
            Assert.That(await b.QuerySingleAsync<int>("SELECT COUNT(*) FROM probe"), Is.Zero);
        }

        await tx.RollbackAsync();
        Assert.That(await a.QuerySingleAsync<bool>(exists, new { Name = secondName }), Is.False);
        Assert.That(await a.QuerySingleAsync<int>("SELECT COUNT(*) FROM probe"), Is.EqualTo(1));
    }
}
