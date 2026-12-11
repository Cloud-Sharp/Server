namespace CloudSharp.Core.UseCases.FileAnalyses.Dtos;

/// <summary>실패·부분 성공 분석 목록과 다음 페이지의 위치 토큰이다. 마지막 페이지의 NextCursor는 null이다.</summary>
public sealed record FileAnalysisPageDto(IReadOnlyList<FileAnalysisDto> Items, string? NextCursor);
