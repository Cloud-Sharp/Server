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

    private static IQueryable<TagEntity> ApplyContinuation(
        IQueryable<TagEntity> query,
        TagListCursor.Position position,
        TagListSort sort,
        bool descending)
    {
        if (sort == TagListSort.Name)
        {
            var normalizedName = position.NormalizedName!;
            var publicId = position.PublicId;
            return descending
                ? query.Where(tag => string.Compare(tag.NormalizedName, normalizedName) < 0
                    || (tag.NormalizedName == normalizedName && tag.PublicId.CompareTo(publicId) < 0))
                : query.Where(tag => string.Compare(tag.NormalizedName, normalizedName) > 0
                    || (tag.NormalizedName == normalizedName && tag.PublicId.CompareTo(publicId) > 0));
        }

        var createdAt = position.CreatedAt!.Value;
        var boundaryPublicId = position.PublicId;
        return descending
            ? query.Where(tag => tag.CreatedAt < createdAt
                || (tag.CreatedAt == createdAt && tag.PublicId.CompareTo(boundaryPublicId) < 0))
            : query.Where(tag => tag.CreatedAt > createdAt
                || (tag.CreatedAt == createdAt && tag.PublicId.CompareTo(boundaryPublicId) > 0));
    }
}
