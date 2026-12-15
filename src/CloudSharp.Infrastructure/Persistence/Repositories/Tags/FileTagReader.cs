using CloudSharp.Core.Abstractions.Persistence.Tags;
using CloudSharp.Core.Domain.Tags;
using CloudSharp.Infrastructure.Persistence.DbContext;
using FluentResults;
using Microsoft.EntityFrameworkCore;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Tags;

internal sealed class FileTagReader(AppDbContext dbContext) : IFileTagReader
{
    public Task<Result<IReadOnlyList<FileTag>>> ReadActiveAsync(
        long fileId,
        CancellationToken cancellationToken = default) =>
        dbContext.ExecuteReadAsync<AppDbContext, IReadOnlyList<FileTag>>(
            async (context, ct) =>
            {
                var rows = await context.FileTags.AsNoTracking()
                    .Where(link => link.FileId == fileId && link.DeletedAt == null)
                    .ToArrayAsync(ct);
                return rows.Select(row => row.ToDomain()).ToArray();
            },
            cancellationToken);
}
