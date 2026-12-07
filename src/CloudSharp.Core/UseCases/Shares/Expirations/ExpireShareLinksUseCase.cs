using FluentResults;
using CloudSharp.Core.Common.Results;

namespace CloudSharp.Core.UseCases.Shares.Expirations;

public sealed class ExpireShareLinksUseCase : IUseCase<ExpireShareLinksCommand, int>
{
    public Task<Result<int>> ExecuteAsync(
        ExpireShareLinksCommand input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        var validation = new ExpireShareLinksCommandValidator().Validate(input);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<int>());
        }

        throw new NotImplementedException();
    }
}
