using CloudSharp.Core.Domain.Files;

namespace CloudSharp.Core.UseCases.Files.Dtos;

public sealed record FileScanDto(FileScanStatus Status, DateTimeOffset UpdatedAt);
