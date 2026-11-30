using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Files.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Files.MetadataUpdates;

public sealed class UpdateFileUseCase : IUseCase<UpdateFileCommand, FileResultDto>
{
    public Task<Result<FileResultDto>> ExecuteAsync(
        UpdateFileCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = new UpdateFileCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<FileResultDto>());
        }

        throw new NotImplementedException();
    }
}
