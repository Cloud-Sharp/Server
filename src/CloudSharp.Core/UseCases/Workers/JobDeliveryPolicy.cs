using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence.Workers;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Workers;
using CloudSharp.Core.Messaging;
using FluentResults;

namespace CloudSharp.Core.UseCases.Workers;

public enum JobDeliveryState { None, Unpublished, InFlight, Succeeded, Quarantined, Suspected }

public static class JobDeliveryPolicy
{
    public static JobDeliveryState Evaluate(JobDeliverySnapshot? snapshot, TimeSpan gracePeriod)
    {
        if (snapshot is null) return JobDeliveryState.None;

        var group = ResponsibleGroup(snapshot);
        var execution = snapshot.Executions.SingleOrDefault(x => x.ConsumerGroup == group);
        if (snapshot.Status == JobPublicationStatus.Dead
            || execution?.Status is JobExecutionStatus.Failed or JobExecutionStatus.Dead
            || snapshot.EventType == "FileAnalysisPlanned" && snapshot.Executions.Any(x =>
                x.Status is JobExecutionStatus.Failed or JobExecutionStatus.Dead
                && x.ErrorCode == ErrorCodes.Job.SchemaUnsupported))
            return JobDeliveryState.Quarantined;

        if (snapshot.Status is JobPublicationStatus.Pending or JobPublicationStatus.Processing)
            return JobDeliveryState.Unpublished;

        return execution?.Status switch
        {
            JobExecutionStatus.Succeeded => JobDeliveryState.Succeeded,
            JobExecutionStatus.Processing => JobDeliveryState.InFlight,
            null when snapshot.ObservedAt - snapshot.PublishedAt!.Value > gracePeriod => JobDeliveryState.Suspected,
            null => JobDeliveryState.InFlight,
            _ => throw new InvalidOperationException("Unexpected execution status."),
        };
    }

    internal static string ResponsibleGroup(JobDeliverySnapshot snapshot) =>
        EventCatalog.AssignJob(EventCatalog.Routes[snapshot.EventType],
            snapshot.EventVersion, snapshot.AnalysisType).ConsumerGroup
        ?? throw new InvalidOperationException("Recovery requires a worker event.");
}

/// <summary>복구 트랜잭션이 대상 행을 잠근 뒤 호출한다. 원본의 발행 상태는 변경하지 않는다.</summary>
public sealed class JobDeliveryGuard(IJobDeliveryStatusReader reader, IJobDeliveryAlerts alerts, TimeSpan gracePeriod)
{
    public async Task<Result<bool>> CanRecoverAsync(string eventType, Guid publicId, CancellationToken ct)
    {
        var read = await reader.ReadLatestAsync(eventType, publicId, ct);
        if (read.IsFailed) return Result.Fail<bool>(read.Errors);

        var state = JobDeliveryPolicy.Evaluate(read.Value, gracePeriod);
        if (state == JobDeliveryState.Suspected)
        {
            var snapshot = read.Value!;
            alerts.Suspected(snapshot.EventId, JobDeliveryPolicy.ResponsibleGroup(snapshot),
                snapshot.ObservedAt - snapshot.PublishedAt!.Value);
        }

        return Result.Ok(state is JobDeliveryState.None or JobDeliveryState.Succeeded);
    }
}
