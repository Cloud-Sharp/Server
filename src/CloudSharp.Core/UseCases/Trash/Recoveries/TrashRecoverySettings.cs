using CloudSharp.Core.Abstractions.Persistence.Trash;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.TrashOperations;

namespace CloudSharp.Core.UseCases.Trash.Recoveries;

public sealed record TrashRecoverySettings
{
    public int MaxAttempts { get; init; } = 5;
    public TimeSpan PendingDelay { get; init; } = TimeSpan.FromMinutes(1);
    public TimeSpan InitialBackoff { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan MaximumBackoff { get; init; } = TimeSpan.FromMinutes(5);
    public TimeSpan Jitter { get; init; } = TimeSpan.FromSeconds(5);

    public bool IsDue(TrashOperationSnapshot operation, DateTimeOffset now) => operation.Status switch
    {
        TrashOperationStatus.Processing => operation.LeaseExpiresAt <= now,
        TrashOperationStatus.Pending => operation.UpdatedAt <= now - PendingDelay,
        TrashOperationStatus.Failed => operation.LastErrorCode != ErrorCodes.Trash.RetryExhausted
            && operation.Attempt < MaxAttempts && operation.CompletedAt <= now - RetryDelay(operation),
        _ => false,
    };

    private TimeSpan RetryDelay(TrashOperationSnapshot operation)
    {
        // 같은 회차는 후보 조회와 잠금 이후에 동일한 시각을 사용한다.
        var jitter = (uint)operation.PublicId.GetHashCode() / (double)uint.MaxValue * Jitter.TotalSeconds;
        var delay = InitialBackoff.TotalSeconds * Math.Pow(2, Math.Max(0, operation.Attempt - 1));
        return TimeSpan.FromSeconds(Math.Min(delay + jitter, MaximumBackoff.TotalSeconds));
    }
}
