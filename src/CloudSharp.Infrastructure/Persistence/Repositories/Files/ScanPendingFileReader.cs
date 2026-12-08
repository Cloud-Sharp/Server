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
