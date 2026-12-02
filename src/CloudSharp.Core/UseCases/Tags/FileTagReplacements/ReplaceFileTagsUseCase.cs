using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Tags.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Tags.FileTagReplacements;

public sealed class ReplaceFileTagsUseCase : IUseCase<ReplaceFileTagsCommand, FileTagSetResultDto>
{
    public Task<Result<FileTagSetResultDto>> ExecuteAsync(
        ReplaceFileTagsCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = new ReplaceFileTagsCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<FileTagSetResultDto>());
        }

        throw new NotImplementedException();
    }
}
