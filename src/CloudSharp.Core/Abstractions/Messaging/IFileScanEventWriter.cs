using CloudSharp.Core.Domain.Files;
using FluentResults;

namespace CloudSharp.Core.Abstractions.Messaging;

/// <summary>파일에 반영한 검사 판정을 Outbox에 등록한다. 파일 변경과 같은 트랜잭션을 사용한다.</summary>
public interface IFileScanEventWriter
{
    /// <summary>PASSED·FAILED·MALICIOUS에 각각 FileScanPassed·FileScanFailed·FileMalwareDetected를 등록한다.</summary>
    Task<Result> AddAsync(
        Guid filePublicId, FileScanStatus status, CancellationToken cancellationToken = default);
}
