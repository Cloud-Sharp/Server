using FluentResults;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.UseCases.Shares.Dtos;

namespace CloudSharp.Core.UseCases.Shares.PolicyUpdates;

public sealed class UpdateShareLinkUseCase(IClock clock) : IUseCase<UpdateShareLinkCommand, ShareLinkResultDto>
{
    public Task<Result<ShareLinkResultDto>> ExecuteAsync(
        UpdateShareLinkCommand input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        var validation = new UpdateShareLinkCommandValidator(clock).Validate(input);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<ShareLinkResultDto>());
        }

        throw new NotImplementedException();
    }
}
