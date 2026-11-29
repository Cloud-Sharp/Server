using CloudSharp.Core.Abstractions.Persistence;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Folders.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Folders.Details;

public sealed class GetFolderUseCase : IUseCase<GetFolderQuery, FolderResultDto>
{
    private IFolderReader? FolderReader { get; }

    public GetFolderUseCase() { }

    internal GetFolderUseCase(IFolderReader folderReader)
    {
        FolderReader = folderReader;
    }

    public Task<Result<FolderResultDto>> ExecuteAsync(
        GetFolderQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var validation = new GetFolderQueryValidator().Validate(query);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<FolderResultDto>());
        }

        return Task.FromException<Result<FolderResultDto>>(new NotImplementedException());
    }
}
