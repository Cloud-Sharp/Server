namespace CloudSharp.Core.UseCases.FileAnalyses.Dtos;

public sealed record RecoverFileAnalysesResultDto(
    int RedeliveredCount,
    int TimedOutCount,
    int ReplannedFileCount);
