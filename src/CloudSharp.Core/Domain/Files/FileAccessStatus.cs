namespace CloudSharp.Core.Domain.Files;

/// <summary>저장하지 않고 시스템 바이러스 스캔 설정으로 계산하는 접근 상태다.</summary>
public enum FileAccessStatus
{
    Available = 1,
    Quarantined,
    Warning,
    Restricted,
}
