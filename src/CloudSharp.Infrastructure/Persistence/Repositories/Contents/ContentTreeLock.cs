using CloudSharp.Core.Abstractions.Persistence.Contents;
using FluentResults;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Contents;

internal sealed class ContentTreeLock : IContentTreeLock
{
    public Task<Result<ContentTreeMountSnapshot?>> AcquireAsync(
        long mountId,
        ContentTreeLockMode mode,
        CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();
}
