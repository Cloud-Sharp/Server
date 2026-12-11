namespace CloudSharp.Core.UseCases.FileAnalyses.Dtos;

/// <summary>관리자용 실패·부분 성공 분석 목록과 다음 페이지의 위치 토큰이다.</summary>
public sealed record AdminFileAnalysisPageDto(IReadOnlyList<AdminFileAnalysisDto> Items, string? NextCursor);
