using CloudSharp.Core.Abstractions.Persistence.Tags;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.UseCases.Tags.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Tags.Listings;

public sealed class ListTagsUseCase : IUseCase<ListTagsQuery, TagPageDto>
{
    private ITagListReader? TagListReader { get; }

    public ListTagsUseCase() { }

    public ListTagsUseCase(ITagListReader tagListReader) => TagListReader = tagListReader;

    public async Task<Result<TagPageDto>> ExecuteAsync(
        ListTagsQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var validation = new ListTagsQueryValidator().Validate(query);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<TagPageDto>();
        }

        if (TagListReader is null)
        {
            return Result.Fail<TagPageDto>(CommonError.DependencyUnavailable());
        }

        var pageResult = await TagListReader.ReadPageAsync(
            query.Space.SpaceId,
            query.Cursor,
            query.Limit,
            query.Sort,
            query.Descending,
            cancellationToken);
        if (pageResult.IsFailed)
        {
            return Result.Fail<TagPageDto>(pageResult.Errors);
        }

        var page = pageResult.Value;
        var items = page.Items.Select(tag => new TagDto(
            tag.PublicId,
            tag.Name,
            tag.Color,
            tag.Status,
            tag.CreatedAt,
            tag.UpdatedAt)).ToArray();
        return Result.Ok(new TagPageDto(items, page.NextCursor));
    }
}
