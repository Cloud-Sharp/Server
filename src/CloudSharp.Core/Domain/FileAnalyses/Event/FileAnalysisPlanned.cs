using CloudSharp.Core.Domain.Common.Event;

namespace CloudSharp.Core.Domain.FileAnalyses.Event;

public sealed record FileAnalysisPlanned(
    Guid FileAnalysisPublicId,
    FileAnalysisType AnalysisType,
    DateTimeOffset AvailableAt,
    DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);
