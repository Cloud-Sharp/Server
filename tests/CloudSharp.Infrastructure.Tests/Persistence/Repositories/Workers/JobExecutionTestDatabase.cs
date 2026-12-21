using CloudSharp.Core.Abstractions.Persistence.Workers;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.UseCases.Notifications;
using CloudSharp.Infrastructure.Notifications;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Repositories.Workers;
using CloudSharp.Infrastructure.Persistence.Transactions;
using CloudSharp.TestSupport.Fakes;
using Dapper;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Testcontainers.PostgreSql;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Workers;

/// <summary>
/// RP-58~63 계약 테스트가 공유하는 PostgreSQL 환경이다. 스키마는 EF 모델로 만들고, 케이스마다
/// <see cref="ResetAsync"/>로 실행 이력·알림·Outbox를 비운다. A·B·C scope와 관찰 연결은 호출자가 각자 만든다.
/// </summary>
internal sealed partial class JobExecutionTestDatabase(string databaseName) : IAsyncDisposable
{
    /// <summary>scope의 IClock 값이다. 저장소가 쓰거나 반환한 DB 시각과 구분한다.</summary>
    public static readonly DateTimeOffset ClockNow = new(2001, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    private PostgreSqlContainer? postgres;
    private ServiceProvider? services;

    public string ConnectionString => postgres!.GetConnectionString();

    public async Task StartAsync()
    {
        postgres = new PostgreSqlBuilder()
            .WithImage("postgres:17-alpine")
            .WithDatabase(databaseName)
            .Build();
        await postgres.StartAsync();
        services = CreateServices(ConnectionString);

        await using var scope = CreateScope();
        await scope.Context.Database.EnsureCreatedAsync();
    }

    public async Task ResetAsync()
    {
        await using var sql = await OpenConnectionAsync();
        await sql.ExecuteAsync(
            "TRUNCATE TABLE users, spaces, notifications, worker_job_executions, outbox_events RESTART IDENTITY CASCADE");
    }

    public JobExecutionScope CreateScope() => new(services!.CreateAsyncScope());

    /// <summary>저장소의 scope와 무관한 관찰 연결을 만든다.</summary>
    public async Task<NpgsqlConnection> OpenConnectionAsync()
    {
        var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    /// <summary>
    /// 저장소 구성에 실행 이력 저장소와 알림 저장소, 고정 시계를 더한다.
    /// JobExecutionRepository는 구현 전이라 운영 DI에 없으므로 여기서만 등록한다.
    /// </summary>
    internal static ServiceProvider CreateServices(string connectionString)
    {
        var services = new ServiceCollection();
        services.AddPostgreSqlPersistence(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:PostgreSql"] = connectionString,
            })
            .Build());
        services.AddSingleton<IClock>(new FakeClock(ClockNow));
        services.TryAddScoped<IJobExecutionRepository, JobExecutionRepository>();
        services.TryAddScoped<INotificationStore, NotificationStore>();
        return services.BuildServiceProvider();
    }

    public async ValueTask DisposeAsync()
    {
        if (services is not null)
        {
            await services.DisposeAsync();
        }

        if (postgres is not null)
        {
            await postgres.DisposeAsync();
        }
    }
}

/// <summary>실행 이력 저장소와 트랜잭션 구성 요소를 하나의 요청 scope로 묶는다.</summary>
internal sealed class JobExecutionScope(AsyncServiceScope scope) : IAsyncDisposable
{
    public AppDbContext Context => scope.ServiceProvider.GetRequiredService<AppDbContext>();
    public DapperDbSession Session => scope.ServiceProvider.GetRequiredService<DapperDbSession>();
    public IJobExecutionRepository Executions => scope.ServiceProvider.GetRequiredService<IJobExecutionRepository>();
    public INotificationStore Notifications => scope.ServiceProvider.GetRequiredService<INotificationStore>();
    public IUnitOfWork UnitOfWork => scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
    public ITransactionExecutor Executor => scope.ServiceProvider.GetRequiredService<ITransactionExecutor>();

    /// <summary>scope의 연결이 현재 트랜잭션에서 쓰는 PostgreSQL 세션 ID를 반환한다.</summary>
    public async Task<int> GetBackendPidAsync(CancellationToken cancellationToken = default) =>
        await Session.Connection.QuerySingleAsync<int>(Session.CreateCommand(
            "SELECT pg_backend_pid()", cancellationToken: cancellationToken));

    /// <summary>scope의 연결과 현재 트랜잭션으로 SQL을 실행한다.</summary>
    public Task<int> ExecuteSqlAsync(
        string sql, object? parameters = null, CancellationToken cancellationToken = default) =>
        Session.Connection.ExecuteAsync(Session.CreateCommand(sql, parameters, cancellationToken: cancellationToken));

    /// <summary>scope의 연결과 현재 트랜잭션으로 행을 읽는다.</summary>
    public async Task<IReadOnlyList<T>> QuerySqlAsync<T>(
        string sql, object? parameters = null, CancellationToken cancellationToken = default) =>
        (await Session.Connection.QueryAsync<T>(Session.CreateCommand(sql, parameters, cancellationToken: cancellationToken)))
        .AsList();

    public ValueTask DisposeAsync() => scope.DisposeAsync();
}
