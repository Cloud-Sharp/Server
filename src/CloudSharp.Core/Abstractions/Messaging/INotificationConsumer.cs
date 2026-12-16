namespace CloudSharp.Core.Abstractions.Messaging;

/// <summary>알림 그룹에서 한 배치를 읽어 처리가 확정된 항목을 확인한다.</summary>
public interface INotificationConsumer
{
    Task<int> ConsumeAsync(CancellationToken cancellationToken);
}
