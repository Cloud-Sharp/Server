using CloudSharp.Core.Domain.Workers;
using FluentResults;

namespace CloudSharp.Core.Abstractions.Persistence.Workers;

public enum JobPublicationStatus { Pending, Processing, Published, Dead }

public sealed record JobGroupExecution(string ConsumerGroup, JobExecutionStatus Status, string? ErrorCode);

public sealed record JobDeliverySnapshot(
    Guid EventId, string EventType, int EventVersion, string? AnalysisType,
    JobPublicationStatus Status, DateTimeOffset? PublishedAt, DateTimeOffset ObservedAt,
    IReadOnlyList<JobGroupExecution> Executions);

public interface IJobDeliveryStatusReader
{
    /// <summary>최신 Outbox와 같은 EventId의 그룹별 이력을 읽는다. 발행 행이 없을 때만 null이다.</summary>
    Task<Result<JobDeliverySnapshot?>> ReadLatestAsync(
        string eventType, Guid aggregatePublicId, CancellationToken cancellationToken = default);
}
