using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Domain.Tags;
using CloudSharp.Infrastructure.Persistence.DbContext;
using FluentResults;
using Microsoft.EntityFrameworkCore;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Files;

internal sealed class FileAnnotationReader(AppDbContext dbContext) : IFileAnnotationReader
{
    public Task<Result<IReadOnlyDictionary<long, FileAnnotationSnapshot>>> ReadAsync(
        IReadOnlyCollection<long> fileIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fileIds);
        cancellationToken.ThrowIfCancellationRequested();

        if (fileIds.Count == 0)
        {
            IReadOnlyDictionary<long, FileAnnotationSnapshot> empty =
                new Dictionary<long, FileAnnotationSnapshot>();
            return Task.FromResult(Result.Ok(empty));
        }

        return dbContext.ExecuteReadAsync(
            async (context, ct) =>
            {
                var rows = await context.FileTags
                    .AsNoTracking()
                    .Where(link => fileIds.Contains(link.FileId) && link.DeletedAt == null)
                    .Join(
                        context.Tags.AsNoTracking().Where(tag => tag.Status == TagStatus.Active),
                        link => link.TagId,
                        tag => tag.Id,
                        (link, tag) => new
                        {
                            link.FileId,
                            Tag = new FileTagReadSnapshot(
                                tag.PublicId,
                                tag.Name,
                                tag.NormalizedName,
                                tag.Color),
                        })
                    .ToListAsync(ct);

                IReadOnlyDictionary<long, FileAnnotationSnapshot> snapshots = rows
                    .GroupBy(row => row.FileId)
                    .ToDictionary(
                        group => group.Key,
                        group => new FileAnnotationSnapshot(
                            LatestMetadataStatus: null,
                            AppliedMetadata: null,
                            HasAppliedThumbnail: false,
                            Tags: group.Select(row => row.Tag).ToArray()));
                return snapshots;
            },
            cancellationToken);
    }
}
