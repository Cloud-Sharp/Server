using FluentResults;
using CloudSharp.Core.Common.Results;

namespace CloudSharp.Core.UseCases.Shares.Cleanups;

public sealed class CleanupShareLinksUseCase : IUseCase<CleanupShareLinksCommand, int>
{
    public Task<Result<int>> ExecuteAsync(
        CleanupShareLinksCommand input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        var validation = new CleanupShareLinksCommandValidator().Validate(input);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<int>());
        }

        throw new NotImplementedException();
    }
}
