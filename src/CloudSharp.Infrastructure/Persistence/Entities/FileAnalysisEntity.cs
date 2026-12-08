using CloudSharp.Core.Domain.FileAnalyses;

namespace CloudSharp.Infrastructure.Persistence.Entities;

public sealed class FileAnalysisEntity
{
    public long Id { get; set; }
    public Guid PublicId { get; set; }
    public long FileId { get; set; }
    public long MountId { get; set; }
    public FileAnalysisType AnalysisType { get; set; }
    public FileAnalysisStatus Status { get; set; }
    public int SchemaVersion { get; set; }
    public string? Provider { get; set; }
    public string? ModelVersion { get; set; }
    public int ExecutionSequence { get; set; }
    public Guid? JobId { get; set; }
    public string? ResultJson { get; set; }
    public string? ErrorCode { get; set; }
    public int Attempt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
}
