using FluentResults;

namespace CloudSharp.Core.UseCases.FileAnalyses.MetadataCompletions;

/// <summary>파일의 첫 METADATA 결과를 반영하는 트랜잭션에서 Magika 그룹 태그를 적용한다.</summary>
internal static class ApplyAutoTagsStep
{
    internal static Task<Result> ExecuteAsync(
        long fileId,
        string magikaGroup,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(fileId);
        ArgumentException.ThrowIfNullOrWhiteSpace(magikaGroup);

        throw new NotImplementedException();
    }
}
