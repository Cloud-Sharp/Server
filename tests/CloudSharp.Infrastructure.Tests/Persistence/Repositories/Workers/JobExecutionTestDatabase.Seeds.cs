using CloudSharp.Core.Domain.Workers;
using Dapper;
using Npgsql;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Workers;

internal sealed partial class JobExecutionTestDatabase
{
    private const string RowColumns = """
        id, job_id, source_event_id, consumer_group, source_stream_id, job_type, job_version,
        status::text AS status, consumer_name, attempt, failure_id, dlq_message_id,
        result_json::text AS result_json, last_error_code, started_at, heartbeat_at,
        lease_expires_at, completed_at
        """;

    /// <summary>관찰 연결의 clock_timestamp()를 UTC 마이크로초 시각으로 읽는다.</summary>
    public static async Task<DateTimeOffset> GetDatabaseTimeAsync(
        NpgsqlConnection connection, CancellationToken cancellationToken = default)
    {
        var value = await connection.QuerySingleAsync<DateTime>(new CommandDefinition(
            "SELECT (clock_timestamp() AT TIME ZONE 'UTC')", cancellationToken: cancellationToken));
        return new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc), TimeSpan.Zero);
    }

    public async Task<DateTimeOffset> GetDatabaseTimeAsync(CancellationToken cancellationToken = default)
    {
        await using var sql = await OpenConnectionAsync();
        return await GetDatabaseTimeAsync(sql, cancellationToken);
    }

    public async Task<long> InsertRowAsync(JobExecutionSeed seed)
    {
        await using var sql = await OpenConnectionAsync();
        return await InsertRowAsync(sql, seed);
    }

    public static Task<long> InsertRowAsync(
        NpgsqlConnection connection, JobExecutionSeed seed, NpgsqlTransaction? transaction = null) =>
        connection.QuerySingleAsync<long>(new CommandDefinition("""
            INSERT INTO worker_job_executions
                (job_id, source_event_id, consumer_group, source_stream_id, job_type, job_version,
                 status, consumer_name, attempt, failure_id, dlq_message_id, result_json, last_error_code,
                 started_at, heartbeat_at, lease_expires_at, completed_at)
            VALUES
                (@JobId, @SourceEventId, @ConsumerGroup, @SourceStreamId, @JobType, @JobVersion,
                 @Status::worker_execution_status_t, @ConsumerName, @Attempt, @FailureId, @DlqMessageId,
                 @ResultJson::jsonb, @LastErrorCode,
                 @StartedAt, @HeartbeatAt, @LeaseExpiresAt, @CompletedAt)
            RETURNING id;
            """, seed, transaction));

    /// <summary>시드한 행의 ID와 함께 스냅샷을 돌려준다.</summary>
    public async Task<JobExecutionRow> SeedAsync(JobExecutionSeed seed)
    {
        await using var sql = await OpenConnectionAsync();
        var id = await InsertRowAsync(sql, seed);
        return await ReadRowByIdAsync(sql, id);
    }

    public async Task<JobExecutionRow?> FindRowAsync(JobExecutionKey key, CancellationToken cancellationToken = default)
    {
        await using var sql = await OpenConnectionAsync();
        return await FindRowAsync(sql, key, cancellationToken: cancellationToken);
    }

    public static async Task<JobExecutionRow?> FindRowAsync(
        NpgsqlConnection connection,
        JobExecutionKey key,
        NpgsqlTransaction? transaction = null,
        CancellationToken cancellationToken = default)
    {
        object? row = await connection.QuerySingleOrDefaultAsync(new CommandDefinition(
            $"SELECT {RowColumns} FROM worker_job_executions WHERE source_event_id = @EventId AND consumer_group = @Group",
            new { EventId = key.SourceEventId, Group = key.ConsumerGroup },
            transaction,
            cancellationToken: cancellationToken));
        return row is null ? null : ToRow(row);
    }

    public async Task<JobExecutionRow?> FindRowByJobIdAsync(Guid jobId, CancellationToken cancellationToken = default)
    {
        await using var sql = await OpenConnectionAsync();
        object? row = await sql.QuerySingleOrDefaultAsync(new CommandDefinition(
            $"SELECT {RowColumns} FROM worker_job_executions WHERE job_id = @JobId",
            new { JobId = jobId },
            cancellationToken: cancellationToken));
        return row is null ? null : ToRow(row);
    }

    public async Task<JobExecutionRow> ReadRowByIdAsync(long id, CancellationToken cancellationToken = default)
    {
        await using var sql = await OpenConnectionAsync();
        return await ReadRowByIdAsync(sql, id, cancellationToken);
    }

    public static async Task<JobExecutionRow> ReadRowByIdAsync(
        NpgsqlConnection connection, long id, CancellationToken cancellationToken = default)
    {
        object row = await connection.QuerySingleAsync(new CommandDefinition(
            $"SELECT {RowColumns} FROM worker_job_executions WHERE id = @Id",
            new { Id = id },
            cancellationToken: cancellationToken));
        return ToRow(row);
    }

    public async Task<IReadOnlyList<JobExecutionRow>> ReadRowsAsync(CancellationToken cancellationToken = default)
    {
        await using var sql = await OpenConnectionAsync();
        var rows = await sql.QueryAsync(new CommandDefinition(
            $"SELECT {RowColumns} FROM worker_job_executions ORDER BY id",
            cancellationToken: cancellationToken));
        return rows.Select(row => ToRow((object)row)).ToArray();
    }

    public async Task<int> CountRowsAsync(CancellationToken cancellationToken = default)
    {
        await using var sql = await OpenConnectionAsync();
        return await sql.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM worker_job_executions", cancellationToken: cancellationToken));
    }

    public async Task<int> CountRowsForKeyAsync(JobExecutionKey key, CancellationToken cancellationToken = default)
    {
        await using var sql = await OpenConnectionAsync();
        return await sql.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM worker_job_executions WHERE source_event_id = @EventId AND consumer_group = @Group",
            new { EventId = key.SourceEventId, Group = key.ConsumerGroup },
            cancellationToken: cancellationToken));
    }

    public async Task<int> CountRowsForJobIdAsync(Guid jobId, CancellationToken cancellationToken = default)
    {
        await using var sql = await OpenConnectionAsync();
        return await sql.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM worker_job_executions WHERE job_id = @JobId",
            new { JobId = jobId },
            cancellationToken: cancellationToken));
    }

    public async Task<int> CountOutboxRowsAsync(CancellationToken cancellationToken = default)
    {
        await using var sql = await OpenConnectionAsync();
        return await sql.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM outbox_events", cancellationToken: cancellationToken));
    }

    public async Task<int> CountNotificationsAsync(Guid sourceEventId, CancellationToken cancellationToken = default)
    {
        await using var sql = await OpenConnectionAsync();
        return await sql.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM notifications WHERE source_event_id = @SourceEventId",
            new { SourceEventId = sourceEventId },
            cancellationToken: cancellationToken));
    }

    public async Task<int> CountNotificationsForUserAsync(
        Guid userPublicId, Guid sourceEventId, CancellationToken cancellationToken = default)
    {
        await using var sql = await OpenConnectionAsync();
        return await sql.ExecuteScalarAsync<int>(new CommandDefinition("""
            SELECT COUNT(*)
            FROM notifications AS n
            JOIN users AS u ON u.id = n.recipient_user_id
            WHERE n.source_event_id = @SourceEventId AND u.public_id = @UserPublicId
            """, new { SourceEventId = sourceEventId, UserPublicId = userPublicId }, cancellationToken: cancellationToken));
    }

    private static JobExecutionRow ToRow(object row)
    {
        dynamic r = row;
        return new JobExecutionRow(
            (long)r.id,
            (Guid)r.job_id,
            (Guid)r.source_event_id,
            (string)r.consumer_group,
            (string)r.source_stream_id,
            (string)r.job_type,
            (int)r.job_version,
            (string)r.status,
            (string)r.consumer_name,
            (int)r.attempt,
            (Guid?)r.failure_id,
            (string?)r.dlq_message_id,
            (string?)r.result_json,
            (string?)r.last_error_code,
            (DateTimeOffset)r.started_at,
            (DateTimeOffset)r.heartbeat_at,
            (DateTimeOffset?)r.lease_expires_at,
            (DateTimeOffset?)r.completed_at);
    }
}
