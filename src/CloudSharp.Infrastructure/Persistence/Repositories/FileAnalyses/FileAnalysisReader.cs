using CloudSharp.Core.Abstractions.Persistence.FileAnalyses;
using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Domain.Common.Event;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Entities;
using FluentResults;
using Microsoft.EntityFrameworkCore;

namespace CloudSharp.Infrastructure.Persistence.Repositories.FileAnalyses;

internal sealed class FileAnalysisReader(AppDbContext db) : IFileAnalysisReader, IFileAnalysisMaintenanceReader
{
    public Task<Result<FileAnalysisReadSnapshot?>> ReadAsync(
        Guid analysisPublicId, CancellationToken cancellationToken = default) =>
        ReadAsync(null, analysisPublicId, cancellationToken);

    public Task<Result<FileAnalysisReadSnapshot?>> ReadAsync(
        long mountId, Guid analysisPublicId, CancellationToken cancellationToken = default) =>
        ReadAsync((long?)mountId, analysisPublicId, cancellationToken);

    private Task<Result<FileAnalysisReadSnapshot?>> ReadAsync(long? mountId, Guid id, CancellationToken token) =>
        db.ExecuteReadAsync(async (context, ct) =>
        {
            var source = context.FileAnalyses.Where(x => x.PublicId == id);
            if (mountId.HasValue) source = source.Where(x => x.MountId == mountId);
            var row = await Project(context, source).SingleOrDefaultAsync(ct);
            return row is null ? null : new FileAnalysisReadSnapshot(row.ToDomain(), row.Space, row.Mount);
        }, token);

    public Task<Result<FileAnalysis?>> FindByIdAsync(
        long analysisId, CancellationToken cancellationToken = default) =>
        db.ExecuteReadAsync(async (context, ct) =>
            (await Project(context, context.FileAnalyses.Where(x => x.Id == analysisId))
                .SingleOrDefaultAsync(ct))?.ToDomain(), cancellationToken);

    public Task<Result<FileAnalysis?>> FindLatestAsync(
        long fileId, FileAnalysisType analysisType, CancellationToken cancellationToken = default) =>
        db.ExecuteReadAsync(async (context, ct) =>
            (await Project(context, context.FileAnalyses
                .Where(x => x.FileId == fileId && x.AnalysisType == analysisType)
                .OrderByDescending(x => x.ExecutionSequence).Take(1)).SingleOrDefaultAsync(ct))?.ToDomain(),
            cancellationToken);

    public Task<Result<IReadOnlySet<FileAnalysisType>>> ReadExistingTypesAsync(
        long fileId, CancellationToken cancellationToken = default) =>
        db.ExecuteReadAsync<AppDbContext, IReadOnlySet<FileAnalysisType>>(async (context, ct) =>
            await context.FileAnalyses.Where(x => x.FileId == fileId)
                .Select(x => x.AnalysisType).Distinct().ToHashSetAsync(ct), cancellationToken);

    public Task<Result<FileMetadataReadSnapshot?>> ReadAppliedMetadataAsync(
        long fileId, CancellationToken cancellationToken = default) =>
        db.ExecuteReadAsync(async (context, ct) =>
            (await AppliedMetadataProjection.Query(context, context.Files.Where(x => x.Id == fileId))
                .SingleOrDefaultAsync(ct))?.ToSnapshot(), cancellationToken);

    public Task<Result<FileAnalysis?>> ReadAnalysisForUpdateAsync(
        Guid analysisPublicId, CancellationToken cancellationToken = default)
    {
        db.RequireTransaction(cancellationToken);
        return db.ExecuteReadAsync(async (context, ct) =>
        {
            var locked = context.FileAnalyses.FromSql(
                $"SELECT * FROM file_analyses WHERE public_id = {analysisPublicId} FOR NO KEY UPDATE");
            return (await Project(context, locked).SingleOrDefaultAsync(ct))?.ToDomain();
        }, cancellationToken);
    }

    public Task<Result<Guid?>> ReadUnplannedFileForUpdateAsync(
        Guid filePublicId, CancellationToken cancellationToken = default)
    {
        db.RequireTransaction(cancellationToken);
        return db.ExecuteReadAsync<AppDbContext, Guid?>(async (context, ct) =>
        {
            // 파일을 바꾸는 저장과 같은 순서(directory_entries, files)로 잠근다.
            // 잠금을 기다리는 동안 커밋된 분석은 아래 별도 문장의 새 스냅샷에서 확인한다.
            var locked = await context.Database.SqlQuery<long>($"""
                SELECT f.id AS "Value" FROM files f JOIN directory_entries e ON e.id = f.id
                WHERE e.public_id = {filePublicId} FOR NO KEY UPDATE OF e, f
                """).ToListAsync(ct);
            if (locked.Count == 0) return null;
            return await Unplanned(context).Where(e => e.PublicId == filePublicId)
                .Select(e => (Guid?)e.PublicId).SingleOrDefaultAsync(ct);
        }, cancellationToken);
    }

    public Task<Result<IReadOnlyList<FileAnalysis>>> ReadPendingForRedeliveryAsync(
        DateTimeOffset initialCreatedBefore, DateTimeOffset retryCreatedBefore, int batchSize, Guid? afterPublicId = null,
        CancellationToken cancellationToken = default) =>
        db.ExecuteReadAsync<AppDbContext, IReadOnlyList<FileAnalysis>>(async (context, ct) =>
        {
            var candidates = context.FileAnalyses.Where(x => x.Status == FileAnalysisStatus.Pending
                    && x.CreatedAt < (x.Attempt == 0 ? initialCreatedBefore : retryCreatedBefore))
                .Where(x => afterPublicId == null || x.PublicId.CompareTo(afterPublicId.Value) > 0)
                .OrderBy(x => x.PublicId).Take(batchSize);
            return (await Project(context, candidates).ToListAsync(ct)).Select(x => x.ToDomain()).ToArray();
        }, cancellationToken);

    public Task<Result<IReadOnlyList<FileAnalysis>>> ReadTimedOutAsync(
        FileAnalysisType analysisType, DateTimeOffset startedBefore, int batchSize, Guid? afterPublicId = null,
        CancellationToken cancellationToken = default) =>
        db.ExecuteReadAsync<AppDbContext, IReadOnlyList<FileAnalysis>>(async (context, ct) =>
        {
            var candidates = context.FileAnalyses.Where(x => x.Status == FileAnalysisStatus.Processing
                    && x.AnalysisType == analysisType && x.StartedAt < startedBefore)
                .Where(x => afterPublicId == null || x.PublicId.CompareTo(afterPublicId.Value) > 0)
                .OrderBy(x => x.PublicId).Take(batchSize);
            return (await Project(context, candidates).ToListAsync(ct)).Select(x => x.ToDomain()).ToArray();
        }, cancellationToken);

    public Task<Result<IReadOnlyList<Guid>>> ReadUnplannedFilePublicIdsAsync(
        DateTimeOffset createdAtOrAfter, DateTimeOffset createdBefore, int batchSize, Guid? afterPublicId = null,
        CancellationToken cancellationToken = default) =>
        db.ExecuteReadAsync<AppDbContext, IReadOnlyList<Guid>>(async (context, ct) =>
            await Unplanned(context).Where(e => e.CreatedAt >= createdAtOrAfter && e.CreatedAt < createdBefore)
                .Where(e => afterPublicId == null || e.PublicId.CompareTo(afterPublicId.Value) > 0)
                .OrderBy(e => e.PublicId).Take(batchSize).Select(e => e.PublicId)
                .ToArrayAsync(ct), cancellationToken);

    private static IQueryable<DirectoryEntryEntity> Unplanned(AppDbContext context) =>
        from entry in context.DirectoryEntries.AsNoTracking()
        join file in context.Files on entry.Id equals file.Id
        join space in context.Spaces on entry.SpaceId equals space.Id
        where entry.EntryType == DirectoryEntryType.File
            && entry.Status != ContentLifecycleStatus.Purging && entry.Status != ContentLifecycleStatus.Purged
            && space.Status != SpaceStatus.Deleting && space.Status != SpaceStatus.Deleted
            && !context.FileAnalyses.Any(x => x.FileId == file.Id && x.AnalysisType == FileAnalysisType.Metadata)
        select entry;

    private static IQueryable<Row> Project(AppDbContext context, IQueryable<FileAnalysisEntity> source) =>
        from analysis in source.AsNoTracking()
        join file in context.DirectoryEntries on analysis.FileId equals file.Id
        join mount in context.Mounts on analysis.MountId equals mount.Id
        join space in context.Spaces on mount.SpaceId equals space.Id
        select new Row(analysis, space.Id, space.PublicId, mount.PublicId, file.PublicId);

    private sealed record Row(FileAnalysisEntity Analysis, long SpaceId, Guid Space, Guid Mount, Guid File)
    {
        internal FileAnalysis ToDomain() => Analysis.ToDomain(SpaceId, new ContentLocation(Space, Mount), File);
    }
}
