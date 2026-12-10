using CloudSharp.Core.Domain.FileAnalyses;

namespace CloudSharp.Core.UseCases.FileAnalyses.Dtos;

public sealed record PlanFileAnalysesResultDto(IReadOnlyList<FileAnalysisType> PlannedTypes, bool MalwareScanSkipped);
