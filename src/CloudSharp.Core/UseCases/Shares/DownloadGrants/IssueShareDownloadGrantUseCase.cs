using FluentResults;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Shares.Dtos;

namespace CloudSharp.Core.UseCases.Shares.DownloadGrants;

public sealed class IssueShareDownloadGrantUseCase : IUseCase<IssueShareDownloadGrantCommand, ShareDownloadGrantDto>
{
    public Task<Result<ShareDownloadGrantDto>> ExecuteAsync(
        IssueShareDownloadGrantCommand input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        var validation = new IssueShareDownloadGrantCommandValidator().Validate(input);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<ShareDownloadGrantDto>());
        }

        throw new NotImplementedException();
    }
}
