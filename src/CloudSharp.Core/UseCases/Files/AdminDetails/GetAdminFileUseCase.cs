using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Files.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Files.AdminDetails;

public sealed class GetAdminFileUseCase : IUseCase<GetAdminFileQuery, AdminFileResultDto>
{
    public Task<Result<AdminFileResultDto>> ExecuteAsync(
        GetAdminFileQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var validation = new GetAdminFileQueryValidator().Validate(query);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<AdminFileResultDto>());
        }

        throw new NotImplementedException();
    }
}
