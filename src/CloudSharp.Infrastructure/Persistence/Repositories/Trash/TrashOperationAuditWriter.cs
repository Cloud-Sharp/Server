using CloudSharp.Core.Abstractions.Persistence.Trash;
using FluentResults;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Trash;

internal sealed class TrashOperationAuditWriter : ITrashOperationAuditWriter
{
    public Task<Result> RecordRequestAsync(
        TrashOperationSnapshot operation, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    public Task<Result> RecordRestartAsync(
        TrashOperationSnapshot operation, long adminUserId, string reason,
        CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();
}
