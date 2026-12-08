using FluentResults;
using File = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Core.Abstractions.Persistence.Files;

/// <summary>활성 트랜잭션에서 파일과 공통 항목 변경을 등록한다. 저장과 커밋은 호출자가 맡는다.</summary>
public interface IFileWriter
{
    /// <summary>조회 시 관찰한 버전을 낙관적 동시성 원본 값으로 사용한다.</summary>
    Task<Result> UpdateAsync(
        File file,
        long expectedVersion,
        CancellationToken cancellationToken = default);
}
