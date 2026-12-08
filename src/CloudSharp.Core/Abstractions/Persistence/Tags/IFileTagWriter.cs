using CloudSharp.Core.Domain.Tags;
using FluentResults;

namespace CloudSharp.Core.Abstractions.Persistence.Tags;

/// <summary>활성 트랜잭션에서 연결을 변경한다. 트랜잭션의 커밋은 호출자가 맡는다.</summary>
public interface IFileTagWriter
{
    Task<Result> AddAsync(FileTag link, CancellationToken cancellationToken = default);

    /// <summary>도메인에서 기록한 삭제 시각을 저장할 변경으로 등록한다.</summary>
    Task<Result> UpdateAsync(FileTag link, CancellationToken cancellationToken = default);

    /// <summary>해당 태그의 삭제되지 않은 연결을 일괄 제거한다.</summary>
    Task<Result> RemoveByTagAsync(long tagId, DateTimeOffset deletedAt, CancellationToken cancellationToken = default);

    /// <summary>원본의 연결을 대상 태그로 옮긴다. 기존 대상 연결과 겹치면 원본을 제거하고, 옮긴 연결의 생성자와 시각은 보존한다.</summary>
    Task<Result> MergeByTagAsync(
        long sourceTagId,
        long targetTagId,
        DateTimeOffset deletedAt,
        CancellationToken cancellationToken = default);
}
