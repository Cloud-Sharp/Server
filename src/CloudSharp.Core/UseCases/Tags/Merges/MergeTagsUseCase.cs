using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Tags.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Tags.Merges;

public sealed class MergeTagsUseCase : IUseCase<MergeTagsCommand, TagResultDto>
{
    public Task<Result<TagResultDto>> ExecuteAsync(
        MergeTagsCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = new MergeTagsCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<TagResultDto>());
        }

        throw new NotImplementedException();
    }
}
