using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Infrastructure.Persistence.DbContext;
using FluentResults;
using Microsoft.EntityFrameworkCore;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Files;

internal sealed class ScanPendingFileReader(AppDbContext dbContext) : IScanPendingFileReader
{
    public Task<Result<IReadOnlyList<ScanPendingFileReadSnapshot>>> ReadAsync(
        DateTimeOffset cutoff,
        int batchSize,
        CancellationToken cancellationToken = default) =>
        dbContext.ExecuteReadAsync(
            async (context, ct) =>
            {
                // 유형·상태 조건을 상수로 두어 부분 인덱스 idx_file_analyses_waiting_scan의 조건과 맞춘다.
                // 이 인덱스가 계획 순서를 주므로 대기 분석 전체를 정렬하지 않고 batch 크기만큼만 읽는다.
                var rows = await (
                    from analysis in context.FileAnalyses.AsNoTracking()
                    join file in context.Files.AsNoTracking()
                        on new { analysis.FileId, analysis.MountId } equals new { FileId = file.Id, file.MountId }
                    join entry in context.DirectoryEntries.AsNoTracking()
                        on new { file.Id, file.MountId } equals new { entry.Id, entry.MountId }
                    where analysis.AnalysisType == FileAnalysisType.MalwareScan
                          && (analysis.Status == FileAnalysisStatus.Pending
                              || analysis.Status == FileAnalysisStatus.Processing)
                          && analysis.CreatedAt < cutoff
                    orderby analysis.CreatedAt, analysis.Id
                    select new { AnalysisId = analysis.Id, File = file, Entry = entry })
                    .Take(batchSize)
                    .ToListAsync(ct);

                IReadOnlyList<ScanPendingFileReadSnapshot> snapshots = rows.Select(row =>
                {
                    row.File.Entry = row.Entry;
                    return new ScanPendingFileReadSnapshot(row.AnalysisId, row.File.ToDomain());
                }).ToArray();
                return snapshots;
            },
            cancellationToken);
}
