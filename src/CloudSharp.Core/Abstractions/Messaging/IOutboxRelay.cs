namespace CloudSharp.Core.Abstractions.Messaging;

/// <summary>발행 가능한 한 묶음을 선점해 처리하고 선점한 행 수를 돌려준다.</summary>
public interface IOutboxRelay
{
    Task<int> PublishBatchAsync(CancellationToken cancellationToken);
}
