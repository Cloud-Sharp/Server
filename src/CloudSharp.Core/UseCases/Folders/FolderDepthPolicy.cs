namespace CloudSharp.Core.UseCases.Folders;

/// <summary>
/// 폴더 깊이 상한이다. Mount 바로 아래 폴더가 1단계이고, 폴더를 둘 위치가 Mount 최상위이면 그 위치의 단계는 0이다.
/// <c>PURGING</c>·<c>PURGED</c> 폴더와 그 아래를 제외한 폴더는 <see cref="MaxDepth"/>단계를 넘을 수 없으며 파일은 단계에 세지 않는다.
/// 조상과 하위 폴더를 읽어야 하므로 생성·이동·복원 유즈케이스가 확인한다.
/// </summary>
internal static class FolderDepthPolicy
{
    internal const int MaxDepth = 100;

    /// <summary>단계가 <paramref name="parentDepth"/>인 위치에 새 폴더를 만들 수 있으면 true다.</summary>
    internal static bool CanCreateUnder(int parentDepth) => parentDepth < MaxDepth;

    /// <summary>
    /// 단계가 <paramref name="destinationDepth"/>인 위치 아래로 옮길 수 있는 폴더 트리의 최대 높이다. 높이는 옮기는 폴더
    /// 자신을 1로 센다. 0이면 어떤 폴더도 옮길 수 없다.
    /// </summary>
    internal static int AllowedHeightUnder(int destinationDepth) => Math.Max(0, MaxDepth - destinationDepth);
}
