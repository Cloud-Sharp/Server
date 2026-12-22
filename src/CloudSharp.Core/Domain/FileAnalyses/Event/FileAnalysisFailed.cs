using CloudSharp.Core.Domain.Common.Event;

namespace CloudSharp.Core.Domain.FileAnalyses.Event;

public sealed record FileAnalysisFailed(
    Guid FileAnalysisPublicId,
    Guid SpacePublicId,
    Guid MountPublicId,
    Guid FilePublicId,
    FileAnalysisType AnalysisType,
    string ErrorCode,
    DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);
