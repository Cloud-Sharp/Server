using FluentResults;

namespace CloudSharp.Core.Abstractions.Persistence.Folders;

/// <summary>
/// 지정 Mount에서 폴더 자신을 1로 센 하위 폴더 트리의 높이가 상한을 넘는지 읽는다. 휴지통에 있는 하위 폴더는 세고,
/// 파일과 <c>PURGING</c>·<c>PURGED</c> 하위 폴더는 세지 않으며 그 아래로도 내려가지 않는다. 폴더를 옮기거나
/// 복원하는 트랜잭션에서 Mount 트리 배타 잠금을 잡은 뒤 호출한다.
/// </summary>
public interface IFolderHeightReader
{
    /// <summary>
    /// 높이가 <paramref name="maxHeight"/>(1 이상)를 넘으면 true다. 상한을 넘는지만 판단하므로
    /// <paramref name="maxHeight"/>보다 한 단계 아래까지만 내려간다. 폴더가 지정 Mount에 없으면 false다.
    /// </summary>
    Task<Result<bool>> ExceedsAsync(
        long mountId,
        long folderId,
        int maxHeight,
        CancellationToken cancellationToken = default);
}
