using CloudSharp.Core.Abstractions.Persistence;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Folders.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Folders.Details;

public sealed class GetFolderUseCase : IUseCase<GetFolderQuery, FolderResultDto>
{
    private IFolderReader? FolderReader { get; }

    public GetFolderUseCase() { }

    public GetFolderUseCase(IFolderReader folderReader)
    {
        FolderReader = folderReader;
    }

    public async Task<Result<FolderResultDto>> ExecuteAsync(
        GetFolderQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var validation = new GetFolderQueryValidator().Validate(query);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<FolderResultDto>();
        }

        if (FolderReader is null)
        {
            return Result.Fail<FolderResultDto>(CommonError.DependencyUnavailable());
        }

        var readResult = await FolderReader.ReadAsync(query.Mount.MountId, query.FolderPublicId, cancellationToken);
        if (readResult.IsFailed)
        {
            return Result.Fail<FolderResultDto>(readResult.Errors);
        }

        var visibleResult = FolderUseCaseSupport.RequireVisible(
            readResult.Value,
            query.Mount,
            query.FolderPublicId);
        if (visibleResult.IsFailed)
        {
            return Result.Fail<FolderResultDto>(visibleResult.Errors);
        }

        var snapshot = visibleResult.Value;
        return Result.Ok(FolderUseCaseSupport.ToResult(query.Mount, snapshot, snapshot.ParentFolderPublicId));
    }
}
