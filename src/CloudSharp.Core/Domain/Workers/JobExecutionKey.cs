namespace CloudSharp.Core.Domain.Workers;

/// <summary>동일 이벤트를 별도 메시지로 받아도 그룹마다 작업은 하나다.</summary>
public readonly record struct JobExecutionKey(Guid SourceEventId, string ConsumerGroup);

public readonly record struct JobDelivery(
    JobExecutionKey Key, string SourceMessageId, string ConsumerName, string JobType, int JobVersion);

/// <summary>점유 회차가 바뀌기 전까지 최초 점유 기간을 사용한다.</summary>
public readonly record struct JobLease(Guid JobId, int Attempt, TimeSpan Duration);

public enum JobExecutionStatus
{
    Processing = 1,
    Succeeded,
    Failed,
    Dead,
}
