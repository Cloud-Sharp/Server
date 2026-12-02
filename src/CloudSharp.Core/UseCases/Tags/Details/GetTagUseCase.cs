using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Tags.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Tags.Details;

public sealed class GetTagUseCase : IUseCase<GetTagQuery, TagResultDto>
{
    public Task<Result<TagResultDto>> ExecuteAsync(
        GetTagQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var validation = new GetTagQueryValidator().Validate(query);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<TagResultDto>());
        }

        throw new NotImplementedException();
    }
}
