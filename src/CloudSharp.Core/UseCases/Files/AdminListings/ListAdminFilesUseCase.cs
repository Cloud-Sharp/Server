using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Files.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Files.AdminListings;

public sealed class ListAdminFilesUseCase : IUseCase<ListAdminFilesQuery, AdminFilePageDto>
{
    private IAdminFileReader? FileReader { get; }

    public ListAdminFilesUseCase() { }

    public ListAdminFilesUseCase(IAdminFileReader fileReader)
    {
        ArgumentNullException.ThrowIfNull(fileReader);
        FileReader = fileReader;
    }

    public async Task<Result<AdminFilePageDto>> ExecuteAsync(
        ListAdminFilesQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var validation = new ListAdminFilesQueryValidator().Validate(query);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<AdminFilePageDto>();
        }

        if (FileReader is null)
        {
            return Result.Fail<AdminFilePageDto>(CommonError.DependencyUnavailable());
        }

        var pageResult = await FileReader.ReadAsync(
            query.ScanStatus,
            query.Released,
            query.Cursor,
            query.Limit,
            cancellationToken);
        if (pageResult.IsFailed)
        {
            return Result.Fail<AdminFilePageDto>(pageResult.Errors);
        }

        var page = pageResult.Value;
        var items = page.Items.Select(item => new AdminFileListItemDto(
            item.FilePublicId,
            item.SpacePublicId,
            item.MountPublicId,
            item.Name,
            item.SizeBytes,
            item.LifecycleStatus,
            item.ScanStatus,
            item.MalwareReleasedAt,
            item.CreatedAt)).ToArray();
        return Result.Ok(new AdminFilePageDto(items, page.NextCursor));
    }
}
