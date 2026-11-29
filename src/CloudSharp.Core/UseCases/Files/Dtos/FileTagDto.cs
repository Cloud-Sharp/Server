using CloudSharp.Core.Domain.Tags;

namespace CloudSharp.Core.UseCases.Files.Dtos;

public sealed record FileTagDto(
    Guid TagPublicId,
    string Name,
    string Color,
    FileTagSource Source,
    decimal? Confidence);
