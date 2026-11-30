namespace CloudSharp.Core.Domain.FileAnalyses;

public enum FileAnalysisStatus
{
    Pending = 1,
    Processing,
    Completed,
    Partial,
    Failed,
}
