using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Infrastructure.Persistence.DbContext;
using FluentResults;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Files;

internal sealed class FileReader(AppDbContext dbContext) : IFileReader
{
    public Task<Result<FileReadSnapshot?>> ReadAsync(
        long mountId,
        Guid filePublicId,
        CancellationToken cancellationToken = default) =>
        dbContext.ExecuteReadAsync<AppDbContext, FileReadSnapshot?>(
            static (_, _) => throw new NotImplementedException(),
            cancellationToken);
}
