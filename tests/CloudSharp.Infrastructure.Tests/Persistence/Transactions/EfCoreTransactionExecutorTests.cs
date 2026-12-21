using System.Data;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Domain.Common.Event;
using CloudSharp.Core.Domain.Sessions.Event;
using CloudSharp.Core.Domain.TrashOperations.Event;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Transactions;
using Dapper;
using FluentResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NUnit.Framework;
using Testcontainers.PostgreSql;

namespace CloudSharp.Infrastructure.Tests.Persistence.Transactions;

[TestFixture]
[Category("Integration")]
[NonParallelizable]
public sealed class EfCoreTransactionExecutorTests
{
    private const string CreateProbeTableSql = """
        CREATE TEMP TABLE transaction_probe (
            id integer PRIMARY KEY,
            source text NOT NULL
        )
        """;

    private PostgreSqlContainer? postgres;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        postgres = new PostgreSqlBuilder()
            .WithImage("postgres:17-alpine")
            .WithDatabase("cloudsharp_transaction_tests")
            .WithUsername("postgres")
            .WithPassword("postgres")
            .Build();

        await postgres.StartAsync();
        await using var database = await CreateDatabaseScopeAsync(initialize: true);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        if (postgres is not null)
        {
            await postgres.DisposeAsync();
        }
    }

    [Test]
    public async Task ExecuteAsync_OnSuccessfulResult_ShouldCommitDapperChange()
    {
        await using var database = await CreateDatabaseScopeAsync();

        var result = await database.TransactionExecutor.ExecuteAsync(async cancellationToken =>
        {
            await InsertWithDapperAsync(database, 1, cancellationToken);
            return Result.Ok();
        });

        var count = await CountRowsAsync(database);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.True);
            Assert.That(count, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task ExecuteAsyncOfT_OnSuccessfulResult_ShouldCommitAndReturnValue()
    {
        await using var database = await CreateDatabaseScopeAsync();

        var result = await database.TransactionExecutor.ExecuteAsync(async cancellationToken =>
        {
            await InsertWithDapperAsync(database, 1, cancellationToken);
            return Result.Ok("committed");
        });

        var count = await CountRowsAsync(database);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.True);
            Assert.That(result.Value, Is.EqualTo("committed"));
            Assert.That(count, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task ExecuteAsync_OnFailedResult_ShouldRollbackDapperChange()
    {
        await using var database = await CreateDatabaseScopeAsync();

        var result = await database.TransactionExecutor.ExecuteAsync(async cancellationToken =>
        {
            await InsertWithDapperAsync(database, 1, cancellationToken);
            return Result.Fail("expected failure");
        });

        var count = await CountRowsAsync(database);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsFailed, Is.True);
            Assert.That(count, Is.Zero);
        });
    }

    [Test]
    public async Task ExecuteAsync_OnException_ShouldRollbackAndRethrow()
    {
        await using var database = await CreateDatabaseScopeAsync();

        async Task<Result> Operation(CancellationToken cancellationToken)
        {
            await InsertWithDapperAsync(database, 1, cancellationToken);
            throw new InvalidOperationException("expected failure");
        }

        var exception = Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await database.TransactionExecutor.ExecuteAsync(Operation));
        var count = await CountRowsAsync(database);

        Assert.Multiple(() =>
        {
            Assert.That(exception!.Message, Is.EqualTo("expected failure"));
            Assert.That(count, Is.Zero);
        });
    }

    [Test]
    public async Task ExecuteAsync_ShouldShareTransactionWithDapperCommand()
    {
        await using var database = await CreateDatabaseScopeAsync();
        System.Data.Common.DbTransaction? dapperTransaction = null;
        System.Data.Common.DbTransaction? efTransaction = null;

        await database.TransactionExecutor.ExecuteAsync(cancellationToken =>
        {
            var command = database.DapperSession.CreateCommand(
                "SELECT 1",
                cancellationToken: cancellationToken);
            dapperTransaction = command.Transaction as System.Data.Common.DbTransaction;
            efTransaction = database.DbContext.Database.CurrentTransaction?.GetDbTransaction();
            return Task.FromResult(Result.Ok());
        });

        Assert.Multiple(() =>
        {
            Assert.That(dapperTransaction, Is.Not.Null);
            Assert.That(dapperTransaction, Is.SameAs(efTransaction));
        });
    }

    [Test]
    public async Task ExecuteAsync_WithRepeatableRead_ShouldApplyIsolationLevel()
    {
        await using var database = await CreateDatabaseScopeAsync();
        string? actualIsolationLevel = null;

        var result = await database.TransactionExecutor.ExecuteAsync(
            async cancellationToken =>
            {
                var command = database.DapperSession.CreateCommand(
                    "SHOW transaction_isolation",
                    cancellationToken: cancellationToken);
                actualIsolationLevel = await database.DapperSession.Connection
                    .QuerySingleAsync<string>(command);
                return Result.Ok();
            },
            IsolationLevel.RepeatableRead);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.True);
            Assert.That(actualIsolationLevel, Is.EqualTo("repeatable read"));
        });
    }

    [Test]
    public async Task ExecuteAsync_WithDapperAndEfCore_ShouldCommitBothChanges()
    {
        await using var database = await CreateDatabaseScopeAsync();

        var result = await database.TransactionExecutor.ExecuteAsync(async cancellationToken =>
        {
            await InsertWithDapperAsync(database, 1, cancellationToken);
            await database.DbContext.Database.ExecuteSqlRawAsync(
                "INSERT INTO transaction_probe (id, source) VALUES (2, 'ef-core')",
                cancellationToken);

            var saveResult = await database.UnitOfWork.SaveChangesAsync(cancellationToken);
            return saveResult.IsSuccess
                ? Result.Ok()
                : Result.Fail(saveResult.Errors);
        });

        var count = await CountRowsAsync(database);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.True);
            Assert.That(count, Is.EqualTo(2));
        });
    }

    [Test]
    public async Task ExecuteAsync_WithDapperAndEfCoreFailure_ShouldRollbackBothChanges()
    {
        await using var database = await CreateDatabaseScopeAsync();

        var result = await database.TransactionExecutor.ExecuteAsync(async cancellationToken =>
        {
            await InsertWithDapperAsync(database, 1, cancellationToken);
            await database.DbContext.Database.ExecuteSqlRawAsync(
                "INSERT INTO transaction_probe (id, source) VALUES (2, 'ef-core')",
                cancellationToken);

            var saveResult = await database.UnitOfWork.SaveChangesAsync(cancellationToken);
            return saveResult.IsSuccess
                ? Result.Fail("expected failure")
                : Result.Fail(saveResult.Errors);
        });

        var count = await CountRowsAsync(database);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsFailed, Is.True);
            Assert.That(count, Is.Zero);
        });
    }

    [Test]
    public async Task ExecuteAsync_WhenNested_ShouldRejectInnerTransaction()
    {
        await using var database = await CreateDatabaseScopeAsync();

        var exception = Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await database.TransactionExecutor.ExecuteAsync(async cancellationToken =>
            {
                await database.TransactionExecutor.ExecuteAsync(
                    _ => Task.FromResult(Result.Ok()),
                    cancellationToken: cancellationToken);
                return Result.Ok();
            }));

        Assert.That(
            exception!.Message,
            Is.EqualTo("Nested database transactions are not supported."));
    }

    [Test]
    public async Task ExecuteAsync_WhenCancelled_ShouldPropagateCancellation()
    {
        await using var database = await CreateDatabaseScopeAsync();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var operationInvoked = false;

        Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await database.TransactionExecutor.ExecuteAsync(
                _ =>
                {
                    operationInvoked = true;
                    return Task.FromResult(Result.Ok());
                },
                cancellationToken: cts.Token));

        Assert.That(operationInvoked, Is.False);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ExecuteMutationAsync_ShouldCollectOnlySuccessfulConditionalWrites(bool matches)
    {
        await using var database = await CreateDatabaseScopeAsync();
        var source = new ProbeAggregate();
        var request = new TrashOperationRequested(Guid.CreateVersion7(), DateTimeOffset.UtcNow);
        source.Record(request);

        var result = await database.TransactionExecutor.ExecuteAsync(async ct =>
        {
            await InsertWithDapperAsync(database, 1, ct);
            var changed = await database.DapperSession.ExecuteMutationAsync(source,
                "UPDATE transaction_probe SET source = 'changed' WHERE id = @id", new { id = matches ? 1 : 2 }, ct);
            Assert.That(changed, Is.EqualTo(matches ? 1 : 0));
            return await database.UnitOfWork.SaveChangesAsync(ct);
        });

        Assert.That(result.IsSuccess, Is.True, result.ToString());
        Assert.That(source.DomainEvents, Has.Count.EqualTo(matches ? 0 : 1));
        Assert.That(await database.DbContext.OutboxEvents.AnyAsync(e => e.EventId == request.EventId), Is.EqualTo(matches));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task ExecuteAsync_ShouldDiscardOnlyTheFailedAttempt(bool generic)
    {
        await using var database = await CreateDatabaseScopeAsync(retry: true);
        var events = database.DbContext.Events;
        var first = new TrashOperationRequested(Guid.CreateVersion7(), DateTimeOffset.UtcNow);
        var second = new TrashOperationRequested(Guid.CreateVersion7(), DateTimeOffset.UtcNow);
        var attempts = 0;
        async Task<Result> Write(CancellationToken ct)
        {
            events.Add(++attempts == 1 ? first : second);
            events.Add(new UserLoggedOut(Guid.CreateVersion7(), DateTimeOffset.UtcNow));
            var saved = await database.UnitOfWork.SaveChangesAsync(ct);
            Assert.That(saved.IsSuccess, Is.True, saved.ToString());
            Assert.That(saved.Value, Is.EqualTo(1));
            if (attempts == 1) throw new NpgsqlException("Transient fault", new IOException());
            return Result.Ok();
        }

        if (generic)
        {
            var result = await database.TransactionExecutor.ExecuteAsync(async ct =>
            {
                await Write(ct);
                return Result.Ok(42);
            });
            Assert.That(result.Value, Is.EqualTo(42));
        }
        else
        {
            Assert.That((await database.TransactionExecutor.ExecuteAsync(Write)).IsSuccess, Is.True);
        }
        Assert.That(attempts, Is.EqualTo(2));
        var committed = await database.DbContext.OutboxEvents
            .Where(e => e.EventId == first.EventId || e.EventId == second.EventId).Select(e => e.EventId).ToArrayAsync();
        Assert.That(committed, Is.EqualTo(new[] { second.EventId }));
    }

    [TestCase("unregistered")]
    [TestCase("invalid")]
    [TestCase("unsaved")]
    public async Task ExecuteAsync_ShouldRejectInvalidOrUnsavedEvents(string reason)
    {
        await using var database = await CreateDatabaseScopeAsync();
        var events = database.DbContext.Events;
        var now = DateTimeOffset.UtcNow;
        Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await database.TransactionExecutor.ExecuteAsync(async ct =>
            {
                await InsertWithDapperAsync(database, 1, ct);
                events.Add(reason switch
                {
                    "unregistered" => new Unregistered(now),
                    "invalid" => new TrashOperationRequested(Guid.Empty, now),
                    _ => new TrashOperationRequested(Guid.CreateVersion7(), now)
                });
                if (reason != "unsaved") await database.UnitOfWork.SaveChangesAsync(ct);
                return Result.Ok();
            }));
        Assert.That(await CountRowsAsync(database), Is.Zero);
    }

    [Test]
    public async Task UpgradeSql_ShouldMatchTheNewDatabaseOutboxSchemaAndEventSources()
    {
        var root = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (root is not null && !System.IO.File.Exists(Path.Combine(root.FullName, "cloudsharp.sln")))
            root = root.Parent;

        await using var connection = new NpgsqlConnection(postgres!.GetConnectionString());
        await connection.OpenAsync();
        await connection.ExecuteAsync("""
            CREATE SCHEMA upgrade;
            SET search_path = upgrade, public;
            CREATE TABLE directory_entries (LIKE public.directory_entries);
            """);
        foreach (var file in new[] { "add_outbox.sql", "add_share_links_and_trash_operations.sql" })
        {
            var script = await System.IO.File.ReadAllTextAsync(Path.Combine(root!.FullName, "ops", "migrations", file));
            await connection.ExecuteAsync(script);
        }

        const string shape = """
            SELECT concat_ws('|', 'column', column_name, udt_name, character_maximum_length,
                is_nullable, is_identity, replace(column_default, 'public.', ''))
            FROM information_schema.columns
            WHERE table_schema = @schema AND table_name = @table
            UNION ALL
            SELECT 'index|' || replace(replace(indexdef, ' ON ' || @schema || '.', ' ON '), 'public.', '')
            FROM pg_indexes
            WHERE schemaname = @schema AND tablename = @table
            UNION ALL
            SELECT 'constraint|' || conname || '|' || replace(pg_get_constraintdef(oid), 'public.', '')
            FROM pg_constraint WHERE conrelid = to_regclass(@schema || '.' || @table)
            """;
        foreach (var table in new[] { "outbox_events", "share_links", "trash_operations" })
        {
            var fresh = await connection.QueryAsync<string>(shape, new { schema = "public", table });
            var upgraded = await connection.QueryAsync<string>(shape, new { schema = "upgrade", table });
            Assert.That(upgraded, Is.EquivalentTo(fresh), table);
        }
        const string entryTable = "directory_entries";
        var freshEntry = await connection.QueryAsync<string>(shape, new { schema = "public", table = entryTable });
        var upgradedEntry = await connection.QueryAsync<string>(shape, new { schema = "upgrade", table = entryTable });
        var foreignKeyAndIndex = freshEntry.Where(x => x.Contains("entries_trash_operation")).ToArray();
        Assert.That(foreignKeyAndIndex, Has.Length.EqualTo(2));
        Assert.That(upgradedEntry.Where(x => x.Contains("entries_trash_operation")), Is.EquivalentTo(foreignKeyAndIndex));
    }

    private sealed record Unregistered(DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);

    private sealed class ProbeAggregate : AggregateRoot
    {
        public void Record(IDomainEvent source) => Raise(source);
    }

    private async Task<DatabaseScope> CreateDatabaseScopeAsync(bool retry = false, bool initialize = false)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:PostgreSql"] = postgres!.GetConnectionString(),
            })
            .Build();
        var services = new ServiceCollection();
        services.AddPostgreSqlPersistence(configuration);
        if (retry)
        {
            services.ConfigureDbContext<AppDbContext>(options =>
                options.UseNpgsql(npgsql => npgsql.EnableRetryOnFailure(1, TimeSpan.Zero, null)));
        }

        var provider = services.BuildServiceProvider();
        var scope = provider.CreateAsyncScope();
        var database = new DatabaseScope(provider, scope);

        if (initialize) await database.DbContext.Database.EnsureCreatedAsync();
        await database.DbContext.Database.OpenConnectionAsync();
        var createCommand = database.DapperSession.CreateCommand(CreateProbeTableSql);
        await database.DapperSession.Connection.ExecuteAsync(createCommand);

        return database;
    }

    private static Task InsertWithDapperAsync(
        DatabaseScope database,
        int id,
        CancellationToken cancellationToken)
    {
        var command = database.DapperSession.CreateCommand(
            "INSERT INTO transaction_probe (id, source) VALUES (@Id, 'dapper')",
            new { Id = id },
            cancellationToken: cancellationToken);
        return database.DapperSession.Connection.ExecuteAsync(command);
    }

    private static Task<int> CountRowsAsync(DatabaseScope database)
    {
        var command = database.DapperSession.CreateCommand(
            "SELECT COUNT(*) FROM transaction_probe");
        return database.DapperSession.Connection.QuerySingleAsync<int>(command);
    }

    private sealed class DatabaseScope : IAsyncDisposable
    {
        private readonly ServiceProvider provider;
        private readonly AsyncServiceScope scope;

        public DatabaseScope(ServiceProvider provider, AsyncServiceScope scope)
        {
            this.provider = provider;
            this.scope = scope;
            DbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            TransactionExecutor = scope.ServiceProvider.GetRequiredService<ITransactionExecutor>();
            UnitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            DapperSession = scope.ServiceProvider.GetRequiredService<DapperDbSession>();
        }

        public AppDbContext DbContext { get; }

        public ITransactionExecutor TransactionExecutor { get; }

        public IUnitOfWork UnitOfWork { get; }

        public DapperDbSession DapperSession { get; }

        public async ValueTask DisposeAsync()
        {
            await scope.DisposeAsync();
            await provider.DisposeAsync();
        }
    }
}
