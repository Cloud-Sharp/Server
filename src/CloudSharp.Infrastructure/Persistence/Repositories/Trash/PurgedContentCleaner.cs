using CloudSharp.Core.Abstractions.Persistence.Trash;
using FluentResults;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Trash;

internal sealed class PurgedContentCleaner : IPurgedContentCleaner
{
    public Task<Result> DeleteExpiredContentAsync(
        DateTimeOffset purgedAtCutoff, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    public Task<Result> DeleteCompletedOperationsAsync(
        DateTimeOffset completedAtCutoff, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();
}
