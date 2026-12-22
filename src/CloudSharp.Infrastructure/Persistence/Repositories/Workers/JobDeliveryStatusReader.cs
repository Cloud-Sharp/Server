using CloudSharp.Core.Abstractions.Persistence.Workers;
using CloudSharp.Core.Domain.Workers;
using CloudSharp.Infrastructure.Persistence.DbContext;
using FluentResults;
using Microsoft.EntityFrameworkCore;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Workers;

internal sealed class JobDeliveryStatusReader(AppDbContext db) : IJobDeliveryStatusReader
{
    public Task<Result<JobDeliverySnapshot?>> ReadLatestAsync(
        string eventType, Guid aggregatePublicId, CancellationToken cancellationToken = default) =>
        db.ExecuteReadAsync<AppDbContext, JobDeliverySnapshot?>(async (context, ct) =>
        {
            var rows = await context.Database.SqlQuery<Row>($"""
                WITH latest AS MATERIALIZED (
                    SELECT event_id, event_type, event_version, payload_json ->> 'analysisType' AS analysis_type,
                           status, published_at, clock_timestamp() AS observed_at
                      FROM outbox_events
                     WHERE event_type = {eventType} AND aggregate_public_id = {aggregatePublicId}
                     ORDER BY occurred_at DESC, id DESC LIMIT 1
                )
                SELECT o.event_id AS "EventId", o.event_type AS "EventType", o.event_version AS "EventVersion",
                       o.analysis_type AS "AnalysisType", o.status::text AS "Publication",
                       o.published_at AS "PublishedAt", o.observed_at AS "ObservedAt",
                       j.consumer_group AS "ConsumerGroup", j.status::text AS "Execution",
                       j.last_error_code AS "ErrorCode"
                  FROM latest o LEFT JOIN worker_job_executions j ON j.source_event_id = o.event_id
                """).ToListAsync(ct);

            if (rows.Count == 0) return null;
            var latest = rows[0];
            return new JobDeliverySnapshot(latest.EventId, latest.EventType, latest.EventVersion, latest.AnalysisType,
                Enum.Parse<JobPublicationStatus>(latest.Publication, true), latest.PublishedAt, latest.ObservedAt,
                rows.Where(row => row.ConsumerGroup is not null)
                    .Select(row => new JobGroupExecution(row.ConsumerGroup!,
                        Enum.Parse<JobExecutionStatus>(row.Execution!, true), row.ErrorCode)).ToArray());
        }, cancellationToken);

    private sealed record Row(
        Guid EventId, string EventType, int EventVersion, string? AnalysisType, string Publication,
        DateTimeOffset? PublishedAt, DateTimeOffset ObservedAt,
        string? ConsumerGroup, string? Execution, string? ErrorCode);
}
