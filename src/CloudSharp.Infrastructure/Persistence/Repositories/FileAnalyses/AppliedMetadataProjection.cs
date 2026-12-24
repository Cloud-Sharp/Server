using System.Text.Json;
using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace CloudSharp.Infrastructure.Persistence.Repositories.FileAnalyses;

/// <summary>
/// 파일의 <c>latest_metadata_analysis_id</c>가 가리키는 결과를 읽는 조회와 매핑이다. 파일을 한 건으로 좁히면 RP-108,
/// 여러 건으로 좁히면 RP-38처럼 한 문장으로 일괄 조회할 수 있다.
/// </summary>
internal static class AppliedMetadataProjection
{
    /// <summary>반영된 결과가 있는 파일만 한 행씩 반환한다.</summary>
    internal static IQueryable<AppliedMetadataRow> Query(AppDbContext context, IQueryable<FileEntity> files) =>
        from file in files.AsNoTracking()
        join analysis in context.FileAnalyses.AsNoTracking()
            on new { AnalysisId = file.LatestMetadataAnalysisId, FileId = file.Id }
            equals new { AnalysisId = (long?)analysis.Id, analysis.FileId }
        where analysis.AnalysisType == FileAnalysisType.Metadata
              && (analysis.Status == FileAnalysisStatus.Completed || analysis.Status == FileAnalysisStatus.Partial)
        select new AppliedMetadataRow(file.Id, analysis.ResultJson!);
}

internal sealed record AppliedMetadataRow(long FileId, string ResultJson)
{
    internal FileMetadataReadSnapshot ToSnapshot()
    {
        using var document = JsonDocument.Parse(ResultJson);
        var root = document.RootElement;
        return new FileMetadataReadSnapshot(
            root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty("previewKind", out var kind)
            && kind.ValueKind == JsonValueKind.String
                ? kind.GetString()
                : null);
    }
}
