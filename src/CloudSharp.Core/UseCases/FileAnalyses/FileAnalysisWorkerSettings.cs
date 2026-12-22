using CloudSharp.Core.Domain.FileAnalyses;

namespace CloudSharp.Core.UseCases.FileAnalyses;

public sealed record FileAnalysisExecutorSettings(
    int SchemaVersion,
    string? Provider,
    string? ModelVersion,
    int MaxAttempts,
    TimeSpan Timeout);

public sealed record FileAnalysisRetrySettings(
    TimeSpan InitialBackoff,
    TimeSpan MaximumBackoff,
    TimeSpan Jitter);

public sealed record FileAnalysisMaintenanceSettings(
    TimeSpan GracePeriod,
    TimeSpan UnplannedFileLookback,
    int BatchSize);

public sealed record FileAnalysisWorkerSettings(
    IReadOnlyDictionary<FileAnalysisType, FileAnalysisExecutorSettings> Executors,
    FileAnalysisRetrySettings Retry,
    FileAnalysisMaintenanceSettings Maintenance,
    int ResultWriteRetryCount,
    int ScanCancellationBatchSize);
