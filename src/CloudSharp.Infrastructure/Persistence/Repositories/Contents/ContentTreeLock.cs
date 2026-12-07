using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Transactions;
using Dapper;
using FluentResults;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Contents;

internal sealed class ContentTreeLock(DapperDbSession session) : IContentTreeLock
{
    private const string LockSharedSql = """
        SELECT space_id AS SpaceId, status::text AS Status
        FROM mounts
        WHERE id = @MountId
        FOR SHARE
        """;

    private const string LockExclusiveSql = """
        SELECT space_id AS SpaceId, status::text AS Status
        FROM mounts
        WHERE id = @MountId
        FOR NO KEY UPDATE
        """;

    public async Task<Result<ContentTreeMountSnapshot?>> AcquireAsync(
        long mountId,
        ContentTreeLockMode mode,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var command = session.CreateCommand(LockSql(mode), new { MountId = mountId }, cancellationToken: cancellationToken);
        if (command.Transaction is null)
        {
            throw new InvalidOperationException("A content tree lock can only be acquired in an active transaction.");
        }

        try
        {
            var row = await session.Connection.QuerySingleOrDefaultAsync<MountRow>(command);
            return Result.Ok<ContentTreeMountSnapshot?>(row?.ToSnapshot());
        }
        catch (Exception exception) when (PostgresAvailabilityErrors.IsDependencyUnavailable(exception))
        {
            return Result.Fail<ContentTreeMountSnapshot?>(CommonError.DependencyUnavailable());
        }
    }

    private static string LockSql(ContentTreeLockMode mode) => mode switch
    {
        ContentTreeLockMode.Shared => LockSharedSql,
        ContentTreeLockMode.Exclusive => LockExclusiveSql,
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "The content tree lock mode is not defined."),
    };

    private sealed record MountRow(long SpaceId, string Status)
    {
        public ContentTreeMountSnapshot ToSnapshot() => new(SpaceId, Status switch
        {
            "ACTIVE" => MountStatus.Active,
            "ARCHIVED" => MountStatus.Archived,
            _ => throw new InvalidOperationException("The Mount has an unsupported persisted status."),
        });
    }
}
