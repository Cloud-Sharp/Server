using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Infrastructure.Persistence.DbContext;
using FluentResults;
using File = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Files;

internal sealed class FileWriter(AppDbContext dbContext) : IFileWriter
{
    public Task<Result> UpdateAsync(
        File file,
        long expectedVersion,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(file);
        cancellationToken.ThrowIfCancellationRequested();

        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("File changes require an active transaction.");
        }

        throw new NotImplementedException();
    }
}
