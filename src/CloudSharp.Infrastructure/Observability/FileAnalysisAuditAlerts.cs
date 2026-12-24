using System.Diagnostics.Metrics;
using CloudSharp.Core.Abstractions.Observability;
using CloudSharp.Infrastructure.Messaging;
using Microsoft.Extensions.Logging;

namespace CloudSharp.Infrastructure.Observability;

/// <summary>롤백과 커밋 결과 불명을 따로 세고, 같은 파일의 반복 경보를 각각 제한한다.</summary>
internal sealed class FileAnalysisAuditAlerts(ILogger<FileAnalysisAuditAlerts> logger) : IFileAnalysisAuditAlerts
{
    private static readonly Meter Meter = new("CloudSharp.Audit");
    private static readonly Counter<long> Failures = Meter.CreateCounter<long>("file_analysis.audit.failures");
    private static readonly Counter<long> UnconfirmedCommits = Meter.CreateCounter<long>("file_analysis.audit.commit_unconfirmed");
    private readonly AlertWindow _window = new();

    public void Failed(FileAnalysisAuditKind kind, Guid filePublicId, Guid analysisPublicId, string cause)
    {
        Failures.Add(1, new KeyValuePair<string, object?>("audit_kind", kind.ToString()));

        // 재시도 감사의 분석 ID는 롤백된 새 실행이라 시도마다 다르다. 같은 파일의 반복 실패를 묶으려고 파일을 키로 쓴다.
        if (_window.ShouldReport($"rollback/{kind}/{filePublicId:N}"))
            logger.LogError(
                "File analysis audit {AuditKind} failed and its changes were rolled back for file {FilePublicId}, analysis {AnalysisPublicId} ({Cause})",
                kind, filePublicId, analysisPublicId, cause);
    }

    public void CommitUnconfirmed(FileAnalysisAuditKind kind, Guid filePublicId, Guid analysisPublicId, string cause)
    {
        UnconfirmedCommits.Add(1, new KeyValuePair<string, object?>("audit_kind", kind.ToString()));
        if (_window.ShouldReport($"unconfirmed/{kind}/{filePublicId:N}"))
            logger.LogError(
                "File analysis audit {AuditKind} commit outcome is unknown for file {FilePublicId}, analysis {AnalysisPublicId} ({Cause})",
                kind, filePublicId, analysisPublicId, cause);
    }
}
