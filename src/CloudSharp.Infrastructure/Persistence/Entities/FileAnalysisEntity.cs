using CloudSharp.Core.Domain.Common.Event;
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

    public FileAnalysis ToDomain(long spaceId, ContentLocation location, Guid filePublicId) =>
        FileAnalysis.Reconstitute(Id, PublicId, FileId, spaceId, MountId, AnalysisType, Status, SchemaVersion,
            Provider, ModelVersion, ExecutionSequence, JobId, ResultJson, ErrorCode, Attempt, CreatedAt, StartedAt,
            CompletedAt, location, filePublicId);

    public static FileAnalysisEntity FromDomain(FileAnalysis analysis)
    {
        ArgumentNullException.ThrowIfNull(analysis);
        var row = new FileAnalysisEntity
        {
            Id = analysis.Id,
            PublicId = analysis.PublicId,
            FileId = analysis.FileId,
            MountId = analysis.MountId,
            AnalysisType = analysis.AnalysisType,
            SchemaVersion = analysis.SchemaVersion,
            Provider = analysis.Provider,
            ModelVersion = analysis.ModelVersion,
            ExecutionSequence = analysis.ExecutionSequence,
            CreatedAt = analysis.CreatedAt,
        };
        row.UpdateFrom(analysis);
        return row;
    }

    public void UpdateFrom(FileAnalysis analysis)
    {
        ArgumentNullException.ThrowIfNull(analysis);
        Status = analysis.Status;
        JobId = analysis.JobId;
        ResultJson = analysis.ResultJson;
        ErrorCode = analysis.ErrorCode;
        Attempt = analysis.Attempt;
        StartedAt = analysis.StartedAt;
        CompletedAt = analysis.CompletedAt;
    }
}
