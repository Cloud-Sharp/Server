using CloudSharp.Core.Domain.Common.Event;

namespace CloudSharp.Core.Domain.FileAnalyses.Event;

public sealed record FileAnalysisCompleted(
    Guid FileAnalysisPublicId,
    Guid SpacePublicId,
    Guid MountPublicId,
    Guid FilePublicId,
    FileAnalysisType AnalysisType,
    DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);
