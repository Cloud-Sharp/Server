using CloudSharp.Core.Abstractions.Persistence.Tags;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Domain.Tags;
using CloudSharp.Core.UseCases.Tags.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Tags.Details;

public sealed class GetTagUseCase : IUseCase<GetTagQuery, TagResultDto>
{
    private ITagReader? TagReader { get; }

    public GetTagUseCase() { }

    public GetTagUseCase(ITagReader tagReader) => TagReader = tagReader;

    public async Task<Result<TagResultDto>> ExecuteAsync(
        GetTagQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var validation = new GetTagQueryValidator().Validate(query);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<TagResultDto>();
        }

        if (TagReader is null)
        {
            return Result.Fail<TagResultDto>(CommonError.DependencyUnavailable());
        }

        var readResult = await TagReader.ReadAsync(
            query.Space.SpaceId,
            query.TagPublicId,
            cancellationToken);
        if (readResult.IsFailed)
        {
            return Result.Fail<TagResultDto>(readResult.Errors);
        }

        var tag = readResult.Value;
        if (tag is null
            || tag.PublicId != query.TagPublicId
            || tag.SpaceId != query.Space.SpaceId
            || tag.Status != TagStatus.Active)
        {
            return Result.Fail<TagResultDto>(CommonError.ResourceNotFound());
        }

        var dto = new TagDto(tag.PublicId, tag.Name, tag.Color, tag.Status, tag.CreatedAt, tag.UpdatedAt);
        return Result.Ok(new TagResultDto(dto, tag.Version));
    }
}
