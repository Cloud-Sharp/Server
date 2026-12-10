using CloudSharp.Core.Domain.FileAnalyses;

namespace CloudSharp.Core.UseCases.FileAnalyses.Dtos;

public sealed record AdminFileAnalysisDto(
    Guid AnalysisPublicId,
    FileAnalysisType AnalysisType,
    FileAnalysisStatus Status,
    string? ErrorCode,
    int Attempt,
    int ExecutionSequence,
    Guid FilePublicId,
    string FileName,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt,
    Guid SpacePublicId,
    Guid MountPublicId,
    string? Provider,
    string? ModelVersion);
