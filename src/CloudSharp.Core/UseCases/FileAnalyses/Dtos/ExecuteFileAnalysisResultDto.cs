using CloudSharp.Core.Domain.FileAnalyses;

namespace CloudSharp.Core.UseCases.FileAnalyses.Dtos;

/// <summary>실행이 없으면 Status는 null이다. OriginalErrorCode는 이번 처리의 원래 원인이다.</summary>
public sealed record ExecuteFileAnalysisResultDto(
    FileAnalysisStatus? Status,
    string? ErrorCode,
    bool RetryScheduled,
    string? OriginalErrorCode);
