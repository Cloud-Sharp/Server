namespace CloudSharp.Core.Abstractions.Observability;

public enum FileAnalysisAuditKind
{
    Retry = 1,
    MalwareDetection,
}

/// <summary>트랜잭션 밖에서 분석 감사의 롤백과 커밋 결과 불명을 구분해 알린다. 원인은 오류 코드나 예외 형식 이름만 쓴다.</summary>
public interface IFileAnalysisAuditAlerts
{
    /// <summary>업무 변경과 감사가 커밋 전에 실패했다.</summary>
    void Failed(FileAnalysisAuditKind kind, Guid filePublicId, Guid analysisPublicId, string cause);

    /// <summary>업무 처리는 성공했으나 커밋 결과를 확인할 수 없다.</summary>
    void CommitUnconfirmed(FileAnalysisAuditKind kind, Guid filePublicId, Guid analysisPublicId, string cause);
}
