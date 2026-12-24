using CloudSharp.Core.Abstractions.Persistence.FileAnalyses;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Entities;
using FluentResults;
using Microsoft.EntityFrameworkCore;

namespace CloudSharp.Infrastructure.Persistence.Repositories.FileAnalyses;

internal sealed class FailedFileAnalysisReader(AppDbContext dbContext) : IFailedFileAnalysisReader
{
    private const int MaximumLimit = 100;

    public async Task<Result<FailedFileAnalysisReadPage>> ReadMountPageAsync(
        long mountId,
        FileAnalysisType? analysisType,
        string? cursor,
        int limit,
        CancellationToken cancellationToken = default)
    {
        var page = await ReadPageAsync(
            mountId,
            analysisType,
            cursor,
            limit,
            rows => rows.Select(row => new FailedFileAnalysisReadItem(
                row.Analysis.PublicId,
                row.Analysis.AnalysisType,
                row.Analysis.Status,
                row.Analysis.ErrorCode,
                row.Analysis.Attempt,
                row.Analysis.ExecutionSequence,
                row.Entry.PublicId,
                row.Entry.Name,
                row.Analysis.CreatedAt,
                row.Analysis.CompletedAt!.Value)),
            item => item,
            cancellationToken);
        return page.IsFailed
            ? Result.Fail<FailedFileAnalysisReadPage>(page.Errors)
            : Result.Ok(new FailedFileAnalysisReadPage(page.Value.Items, page.Value.NextCursor));
    }

    public async Task<Result<AdminFailedFileAnalysisReadPage>> ReadAdminPageAsync(
        FileAnalysisType? analysisType,
        string? cursor,
        int limit,
        CancellationToken cancellationToken = default)
    {
        var page = await ReadPageAsync(
            mountId: null,
            analysisType,
            cursor,
            limit,
            rows => rows.Select(row => new AdminFailedFileAnalysisReadItem(
                new FailedFileAnalysisReadItem(
                    row.Analysis.PublicId,
                    row.Analysis.AnalysisType,
                    row.Analysis.Status,
                    row.Analysis.ErrorCode,
                    row.Analysis.Attempt,
                    row.Analysis.ExecutionSequence,
                    row.Entry.PublicId,
                    row.Entry.Name,
                    row.Analysis.CreatedAt,
                    row.Analysis.CompletedAt!.Value),
                row.Space.PublicId,
                row.Mount.PublicId,
                row.Analysis.Provider,
                row.Analysis.ModelVersion)),
            item => item.Analysis,
            cancellationToken);
        return page.IsFailed
            ? Result.Fail<AdminFailedFileAnalysisReadPage>(page.Errors)
            : Result.Ok(new AdminFailedFileAnalysisReadPage(page.Value.Items, page.Value.NextCursor));
    }

    private Task<Result<(IReadOnlyList<TItem> Items, string? NextCursor)>> ReadPageAsync<TItem>(
        long? mountId,
        FileAnalysisType? analysisType,
        string? cursor,
        int limit,
        Func<IQueryable<Row>, IQueryable<TItem>> project,
        Func<TItem, FailedFileAnalysisReadItem> analysisOf,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, MaximumLimit);

        KeysetCursor.Position? position = null;
        if (cursor is not null)
        {
            if (!KeysetCursor.TryRead(cursor, out var parsed) || parsed.SortValue is null)
            {
                return Task.FromResult(
                    Result.Fail<(IReadOnlyList<TItem>, string?)>(KeysetCursor.Invalid()));
            }

            position = parsed;
        }

        return dbContext.ExecuteReadAsync<AppDbContext, (IReadOnlyList<TItem>, string?)>(
            async (context, ct) =>
            {
                var query = EligibleRows(context);
                if (mountId is { } scopedMountId)
                {
                    query = query.Where(row => row.Analysis.MountId == scopedMountId);
                }

                if (analysisType is { } type)
                {
                    query = query.Where(row => row.Analysis.AnalysisType == type);
                }

                if (position is { SortValue: { } completedAt, PublicId: var publicId })
                {
                    // 행 값 비교는 인덱스 범위 조건이 되어 cursor 앞의 행을 읽지 않는다.
                    query = query.Where(row => EF.Functions.LessThan(
                        ValueTuple.Create(row.Analysis.CompletedAt!.Value, row.Analysis.PublicId),
                        ValueTuple.Create(completedAt, publicId)));
                }

                var items = await project(query
                        .OrderByDescending(row => row.Analysis.CompletedAt)
                        .ThenByDescending(row => row.Analysis.PublicId)
                        .Take(limit + 1))
                    .ToListAsync(ct);
                if (items.Count <= limit)
                {
                    return (items, null);
                }

                items.RemoveAt(limit);
                var last = analysisOf(items[^1]);
                return (items, KeysetCursor.Issue(last.AnalysisPublicId, last.CompletedAt));
            },
            cancellationToken);
    }

    /// <summary>
    /// 최신 실행이 실패·부분 성공으로 끝난 행이다. 더 큰 순서의 실행이 있는지는 상태·유형 필터·schema version·cursor와
    /// 관계없이 확인한다. 이 중 하나라도 안쪽 조회에 넣으면 이미 재시도한 실패가 다시 나온다.
    /// </summary>
    private static IQueryable<Row> EligibleRows(AppDbContext context) =>
        from analysis in context.FileAnalyses.AsNoTracking()
        join entry in context.DirectoryEntries.AsNoTracking()
            on new { Id = analysis.FileId, analysis.MountId } equals new { entry.Id, entry.MountId }
        join mount in context.Mounts.AsNoTracking()
            on analysis.MountId equals mount.Id
        join space in context.Spaces.AsNoTracking()
            on mount.SpaceId equals space.Id
        where (analysis.Status == FileAnalysisStatus.Failed || analysis.Status == FileAnalysisStatus.Partial)
              && analysis.ErrorCode != ErrorCodes.FileAnalysis.ScanDisabled
              && analysis.ErrorCode != ErrorCodes.FileAnalysis.TargetUnavailable
              && entry.Status != ContentLifecycleStatus.Purging
              && entry.Status != ContentLifecycleStatus.Purged
              && space.Status != SpaceStatus.Deleting
              && space.Status != SpaceStatus.Deleted
              && !context.FileAnalyses.Any(newer =>
                  newer.FileId == analysis.FileId
                  && newer.AnalysisType == analysis.AnalysisType
                  && newer.ExecutionSequence > analysis.ExecutionSequence)
        select new Row { Analysis = analysis, Entry = entry, Mount = mount, Space = space };

    private sealed class Row
    {
        public required FileAnalysisEntity Analysis { get; init; }
        public required DirectoryEntryEntity Entry { get; init; }
        public required MountEntity Mount { get; init; }
        public required SpaceEntity Space { get; init; }
    }
}
