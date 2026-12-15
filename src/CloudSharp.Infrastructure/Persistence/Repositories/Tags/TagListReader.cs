using CloudSharp.Core.Abstractions.Persistence.Tags;
using CloudSharp.Core.Domain.Tags;
using CloudSharp.Core.UseCases.Tags.Listings;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Entities;
using FluentResults;
using Microsoft.EntityFrameworkCore;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Tags;

internal sealed class TagListReader(AppDbContext dbContext) : ITagListReader
{
    public Task<Result<TagReadPage>> ReadPageAsync(
        long spaceId,
        string? cursor,
        int limit,
        TagListSort sort,
        bool descending,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (limit is < 1 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(limit));
        }

        TagListCursor.Position? position = null;
        if (cursor is not null)
        {
            if (!TagListCursor.TryRead(cursor, sort, out var parsed))
            {
                return Task.FromResult(Result.Fail<TagReadPage>(TagListCursor.Invalid()));
            }

            position = parsed;
        }

        return dbContext.ExecuteReadAsync(
            async (context, ct) =>
            {
                var query = context.Tags.AsNoTracking()
                    .Where(tag => tag.SpaceId == spaceId && tag.Status == TagStatus.Active);

                if (position is { } continuation)
                {
                    query = ApplyContinuation(query, continuation, sort, descending);
                }

                query = (sort, descending) switch
                {
                    (TagListSort.Name, false) => query
                        .OrderBy(tag => tag.NormalizedName)
                        .ThenBy(tag => tag.PublicId),
                    (TagListSort.Name, true) => query
                        .OrderByDescending(tag => tag.NormalizedName)
                        .ThenByDescending(tag => tag.PublicId),
                    (TagListSort.CreatedAt, false) => query
                        .OrderBy(tag => tag.CreatedAt)
                        .ThenBy(tag => tag.PublicId),
                    (TagListSort.CreatedAt, true) => query
                        .OrderByDescending(tag => tag.CreatedAt)
                        .ThenByDescending(tag => tag.PublicId),
                    _ => throw new ArgumentOutOfRangeException(nameof(sort), sort, "The tag list sort is not defined."),
                };

                var rows = await query.Take(limit + 1).ToArrayAsync(ct);
                var items = rows.Take(limit).Select(row => row.ToDomain()).ToArray();
                if (rows.Length <= limit)
                {
                    return new TagReadPage(items, null);
                }

                var last = items[^1];
                var nextCursor = sort == TagListSort.Name
                    ? TagListCursor.Issue(last.PublicId, last.NormalizedName)
                    : TagListCursor.Issue(last.PublicId, last.CreatedAt);
                return new TagReadPage(items, nextCursor);
            },
            cancellationToken);
    }

    // 행 값 비교는 인덱스 범위 조건이 되어 cursor 위치와 관계없이 경계부터 읽는다.
    // a < x OR (a = x AND b < y)로 펼치면 cursor 앞의 행을 모두 읽고 버린다(Tag Repository 기본값 4).
    private static IQueryable<TagEntity> ApplyContinuation(
        IQueryable<TagEntity> query,
        TagListCursor.Position position,
        TagListSort sort,
        bool descending)
    {
        var publicId = position.PublicId;
        if (sort == TagListSort.Name)
        {
            var normalizedName = position.NormalizedName!;
            return descending
                ? query.Where(tag => EF.Functions.LessThan(
                    ValueTuple.Create(tag.NormalizedName, tag.PublicId),
                    ValueTuple.Create(normalizedName, publicId)))
                : query.Where(tag => EF.Functions.GreaterThan(
                    ValueTuple.Create(tag.NormalizedName, tag.PublicId),
                    ValueTuple.Create(normalizedName, publicId)));
        }

        var createdAt = position.CreatedAt!.Value;
        return descending
            ? query.Where(tag => EF.Functions.LessThan(
                ValueTuple.Create(tag.CreatedAt, tag.PublicId),
                ValueTuple.Create(createdAt, publicId)))
            : query.Where(tag => EF.Functions.GreaterThan(
                ValueTuple.Create(tag.CreatedAt, tag.PublicId),
                ValueTuple.Create(createdAt, publicId)));
    }
}
