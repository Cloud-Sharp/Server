using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Infrastructure.Persistence.DbContext;
using FluentResults;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Files;

internal sealed class FileAnnotationReader(AppDbContext dbContext) : IFileAnnotationReader
{
    public Task<Result<IReadOnlyDictionary<long, FileAnnotationSnapshot>>> ReadAsync(
        IReadOnlyCollection<long> fileIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fileIds);

        return dbContext.ExecuteReadAsync<AppDbContext, IReadOnlyDictionary<long, FileAnnotationSnapshot>>(
            static (_, _) => throw new NotImplementedException(),
            cancellationToken);
    }
}
