using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Files.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Files.AdminListings;

public sealed class ListAdminFilesUseCase : IUseCase<ListAdminFilesQuery, AdminFilePageDto>
{
    public Task<Result<AdminFilePageDto>> ExecuteAsync(
        ListAdminFilesQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var validation = new ListAdminFilesQueryValidator().Validate(query);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<AdminFilePageDto>());
        }

        throw new NotImplementedException();
    }
}
