using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Files.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Files.Details;

public sealed class GetFileUseCase : IUseCase<GetFileQuery, FileResultDto>
{
    public Task<Result<FileResultDto>> ExecuteAsync(
        GetFileQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var validation = new GetFileQueryValidator().Validate(query);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<FileResultDto>());
        }

        throw new NotImplementedException();
    }
}
