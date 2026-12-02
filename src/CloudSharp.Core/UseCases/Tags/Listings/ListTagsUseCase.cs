using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Tags.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Tags.Listings;

public sealed class ListTagsUseCase : IUseCase<ListTagsQuery, TagPageDto>
{
    public Task<Result<TagPageDto>> ExecuteAsync(
        ListTagsQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var validation = new ListTagsQueryValidator().Validate(query);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<TagPageDto>());
        }

        throw new NotImplementedException();
    }
}
