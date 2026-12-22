using CloudSharp.Core.Domain.FileAnalyses;
using FluentResults;

namespace CloudSharp.Core.Abstractions.Persistence.FileAnalyses;

/// <summary>호출자가 계산한 UTC 기준 시각을 사용해 복구 후보를 PublicId 오름차순으로 읽는다. 커서와 같은 ID는 제외한다.</summary>
public interface IFileAnalysisMaintenanceReader
{
    Task<Result<FileAnalysis?>> ReadAnalysisForUpdateAsync(
        Guid analysisPublicId, CancellationToken cancellationToken = default);

    /// <summary>파일 잠금을 얻은 뒤에도 계획 대상이고 메타데이터 이력이 없을 때만 ID를 반환한다.</summary>
    Task<Result<Guid?>> ReadUnplannedFileForUpdateAsync(
        Guid filePublicId, CancellationToken cancellationToken = default);

    /// <summary>
    /// 생성 시각이 각 기준보다 앞선 PENDING 실행을 읽는다. 시도 수가 0이면 첫 기준을, 1 이상이면 재시도 기준을 적용한다.
    /// </summary>
    Task<Result<IReadOnlyList<FileAnalysis>>> ReadPendingForRedeliveryAsync(
        DateTimeOffset initialCreatedBefore,
        DateTimeOffset retryCreatedBefore,
        int batchSize,
        Guid? afterPublicId = null,
        CancellationToken cancellationToken = default);

    /// <summary>지정 유형의 PROCESSING 실행 중 시작 시각이 기준보다 앞선 실행을 읽는다.</summary>
    Task<Result<IReadOnlyList<FileAnalysis>>> ReadTimedOutAsync(
        FileAnalysisType analysisType,
        DateTimeOffset startedBefore,
        int batchSize,
        Guid? afterPublicId = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 하한을 포함하고 상한을 제외한 생성 구간에서 METADATA 이력이 없는 파일 PublicId를 읽는다.
    /// PURGING·PURGED 파일과 DELETING·DELETED Space의 파일은 제외한다.
    /// </summary>
    Task<Result<IReadOnlyList<Guid>>> ReadUnplannedFilePublicIdsAsync(
        DateTimeOffset createdAtOrAfter,
        DateTimeOffset createdBefore,
        int batchSize,
        Guid? afterPublicId = null,
        CancellationToken cancellationToken = default);
}
