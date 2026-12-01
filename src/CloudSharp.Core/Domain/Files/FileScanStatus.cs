namespace CloudSharp.Core.Domain.Files;

/// <summary>최신 바이러스 스캔 판정이다. SKIPPED는 스캔이 꺼져 있어 검사하지 않은 파일이다.</summary>
public enum FileScanStatus
{
    Pending = 1,
    Passed,
    Failed,
    Malicious,
    Skipped,
}
