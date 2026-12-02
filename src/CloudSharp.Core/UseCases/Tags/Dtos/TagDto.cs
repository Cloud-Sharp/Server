using CloudSharp.Core.Domain.Tags;

namespace CloudSharp.Core.UseCases.Tags.Dtos;

public sealed record TagDto(
    Guid TagPublicId,
    string Name,
    string Color,
    TagStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);
