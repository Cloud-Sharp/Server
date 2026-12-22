using CloudSharp.Core.UseCases;
using FluentResults;

namespace CloudSharp.Core.Tests.UseCases.Workers;

/// <summary>처리기가 부르는 유즈케이스 대역이다. 정해 둔 결과를 차례로 돌려주고 입력과 토큰을 기록한다.</summary>
internal sealed class RecordingUseCase<TInput, TOutput>(params Result<TOutput>[] results) : IUseCase<TInput, TOutput>
{
    private readonly Queue<Result<TOutput>> _results = new(results);

    public List<(TInput Input, CancellationToken Token)> Calls { get; } = [];

    public Task<Result<TOutput>> ExecuteAsync(TInput input, CancellationToken cancellationToken = default)
    {
        Calls.Add((input, cancellationToken));
        return Task.FromResult(_results.Dequeue());
    }
}
