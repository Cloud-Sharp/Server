using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Messaging;
using CloudSharp.Infrastructure.Persistence.DbContext;
using FluentResults;
using StackExchange.Redis;

namespace CloudSharp.Infrastructure.Messaging;

/// <summary>처리기 밖으로 전파된 공급자 연결 장애와 PostgreSQL이 경합으로 되돌린 트랜잭션만 Core의 일시 장애로 분류한다.</summary>
internal sealed class AvailabilityAwareJobHandler(IJobHandler inner) : IJobHandler
{
    public string ConsumerGroup => inner.ConsumerGroup;
    public string EventType => inner.EventType;
    public IReadOnlySet<int> SupportedVersions => inner.SupportedVersions;
    public JobMode Mode => inner.Mode;
    public int ContractVersion => inner.ContractVersion;

    public async Task<Result<JobOutcome>> HandleAsync(
        JobContext context, StreamEvent message, CancellationToken cancellationToken = default)
    {
        try
        {
            return await inner.HandleAsync(context, message, cancellationToken);
        }
        catch (Exception error) when (error is RedisConnectionException
            || PostgresAvailabilityErrors.IsDependencyUnavailable(error)
            || PostgresAvailabilityErrors.IsRolledBackByContention(error))
        {
            return Result.Fail<JobOutcome>(CommonError.DependencyUnavailable());
        }
    }
}
