using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.UseCases;

namespace CloudSharp.Api.Workers;

/// <summary>
/// 업무 복구 유즈케이스를 주기마다 한 번씩 실행한다. 첫 실행도 한 주기 뒤다. 시작하자마자 확인하면 중단된 동안 쌓인
/// 메시지를 소비자가 읽기 전에 전달 유실로 의심한다.
/// </summary>
internal sealed class RecoveryWorker<TCommand, TResult>(
    TimeSpan interval, IServiceScopeFactory scopes, ILogger<RecoveryWorker<TCommand, TResult>> logger) : BackgroundService
    where TCommand : new()
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(interval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var recovery = scope.ServiceProvider.GetRequiredService<IUseCase<TCommand, TResult>>();
                var result = await recovery.ExecuteAsync(new TCommand(), stoppingToken);
                if (result.IsFailed)
                {
                    logger.LogError("Recovery {Recovery} stopped early and will run again next period ({ErrorCodes})",
                        typeof(TCommand).Name, result.Errors.Select(error =>
                            error.Metadata.GetValueOrDefault(CloudSharpError.ErrorCodeMetadataKey)).ToArray());
                }
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError("Recovery {Recovery} interrupted ({ErrorType})", typeof(TCommand).Name, ex.GetType().Name);
            }
        }
    }
}
