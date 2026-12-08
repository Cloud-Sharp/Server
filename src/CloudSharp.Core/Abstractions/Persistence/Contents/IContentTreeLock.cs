using CloudSharp.Core.Domain.Mounts;
using FluentResults;

namespace CloudSharp.Core.Abstractions.Persistence.Contents;

public enum ContentTreeLockMode
{
    Shared = 1,
    Exclusive,
}

public sealed record ContentTreeMountSnapshot(long SpaceId, MountStatus Status);

/// <summary>현재 트랜잭션에서 Mount 행을 잠그고, 잠금을 획득한 시점의 Space 소속과 상태를 반환한다.</summary>
public interface IContentTreeLock
{
    /// <summary>Mount가 없으면 성공한 null이다. 활성 트랜잭션 없이 호출하면 예외를 던진다.</summary>
    Task<Result<ContentTreeMountSnapshot?>> AcquireAsync(
        long mountId,
        ContentTreeLockMode mode,
        CancellationToken cancellationToken = default);
}
