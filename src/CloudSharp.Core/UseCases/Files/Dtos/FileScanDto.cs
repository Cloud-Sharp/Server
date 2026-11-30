using CloudSharp.Core.Domain.Files;

namespace CloudSharp.Core.UseCases.Files.Dtos;

/// <summary>파일의 최신 바이러스 스캔 판정이다.</summary>
public sealed record FileScanDto(FileScanStatus Status);
