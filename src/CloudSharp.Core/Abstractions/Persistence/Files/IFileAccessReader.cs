using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.Spaces;
using FluentResults;
using File = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Core.Abstractions.Persistence.Files;

/// <summary>파일·Space·Mount와 파일 부모부터 최상위까지의 조상 사슬을 함께 읽은 snapshot이다.</summary>
public sealed record FileAccessReadSnapshot(
    File File,
    IReadOnlyList<FolderAncestor> Ancestors,
    SpaceStatus SpaceStatus,
    MountStatus MountStatus);

public interface IFileAccessReader
{
    Task<Result<FileAccessReadSnapshot?>> FindByPublicIdAsync(
        long mountId, Guid filePublicId, CancellationToken cancellationToken = default);

    Task<Result<FileAccessReadSnapshot?>> FindByIdAsync(
        long fileId, CancellationToken cancellationToken = default);

    /// <summary>현재 트랜잭션에서 파일의 수명 주기와 Space 상태가 바뀌지 않도록 잠근 뒤 최신 값을 읽는다.</summary>
    Task<Result<FileAccessReadSnapshot?>> FindByIdForUpdateAsync(
        long fileId, CancellationToken cancellationToken = default);
}
