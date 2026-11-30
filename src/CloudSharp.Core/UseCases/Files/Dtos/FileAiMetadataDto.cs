using CloudSharp.Core.Domain.FileAnalyses;

namespace CloudSharp.Core.UseCases.Files.Dtos;

public sealed record FileAiMetadataDto(FileAnalysisStatus Status, int SchemaVersion, string? Summary);
