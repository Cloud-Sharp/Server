using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Infrastructure.Persistence.DbContext;
using FluentResults;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Files;

internal sealed class FileAccessReader(AppDbContext dbContext) : IFileAccessReader
{
    public Task<Result<FileAccessReadSnapshot?>> FindByPublicIdAsync(
        long mountId, Guid filePublicId, CancellationToken cancellationToken = default) =>
        dbContext.ExecuteReadAsync<AppDbContext, FileAccessReadSnapshot?>(
            static (_, _) => throw new NotImplementedException(),
            cancellationToken);

    public Task<Result<FileAccessReadSnapshot?>> FindByIdAsync(
        long fileId, CancellationToken cancellationToken = default) =>
        dbContext.ExecuteReadAsync<AppDbContext, FileAccessReadSnapshot?>(
            static (_, _) => throw new NotImplementedException(),
            cancellationToken);
}
