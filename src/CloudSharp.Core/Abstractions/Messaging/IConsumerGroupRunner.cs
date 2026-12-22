namespace CloudSharp.Core.Abstractions.Messaging;

/// <summary>한 그룹의 인계와 신규 배치를 순차 처리한다. 종료 시 진행 중인 한 건만 유예한다.</summary>
public interface IConsumerGroupRunner
{
    string ConsumerGroup { get; }
    Task<int> ConsumeAsync(CancellationToken stoppingToken);
}
