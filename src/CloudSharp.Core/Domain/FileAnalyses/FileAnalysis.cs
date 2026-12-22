using CloudSharp.Core.Domain.Common.Event;
using CloudSharp.Core.Domain.FileAnalyses.Event;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using FluentResults;
using FluentValidation;

namespace CloudSharp.Core.Domain.FileAnalyses;

/// <summary>파일 분석 한 번의 실행과 그 결과를 관리한다.</summary>
public sealed class FileAnalysis : AggregateRoot
{
    private static readonly CreationValidator CreateValidator = new();
    private static readonly FileAnalysisResultValidator ResultValidator = new();
    private static readonly ErrorCodeValidator OutcomeCodeValidator = new();

    public long Id { get; private set; }
    public ContentLocation Location { get; private init; }
    public Guid FilePublicId { get; private init; }
    public Guid PublicId { get; private set; }
    public long FileId { get; private set; }
    public long SpaceId { get; private set; }
    public long MountId { get; private set; }
    public FileAnalysisType AnalysisType { get; private set; }
    public FileAnalysisStatus Status { get; private set; }
    public int SchemaVersion { get; private set; }
    public string? Provider { get; private set; }
    public string? ModelVersion { get; private set; }
    public int ExecutionSequence { get; private set; }
    public Guid? JobId { get; private set; }
    public string? ResultJson { get; private set; }
    public string? ErrorCode { get; private set; }
    public int Attempt { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? StartedAt { get; private set; }
    public DateTimeOffset? CompletedAt { get; private set; }

    private FileAnalysis() { }

    public static bool SupportsSchemaVersion(int schemaVersion) => schemaVersion == 1;

    public static Result<FileAnalysis> Create(
        long fileId, long spaceId, long mountId, FileAnalysisType analysisType, int schemaVersion,
        DateTimeOffset now, int executionSequence = 1, string? provider = null, string? modelVersion = null,
        DateTimeOffset? availableAt = null, ContentLocation location = default, Guid filePublicId = default)
    {
        if (availableAt is { } due && (due.Offset != TimeSpan.Zero || due < now))
        {
            return Result.Fail<FileAnalysis>(InvalidState("Availability must be UTC and cannot precede creation."));
        }

        var analysis = new FileAnalysis
        {
            Location = location,
            FilePublicId = filePublicId,
            FileId = fileId,
            SpaceId = spaceId,
            MountId = mountId,
            AnalysisType = analysisType,
            Status = FileAnalysisStatus.Pending,
            SchemaVersion = schemaVersion,
            Provider = provider,
            ModelVersion = modelVersion,
            ExecutionSequence = executionSequence,
            CreatedAt = now,
        };

        var validation = CreateValidator.Validate(analysis);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<FileAnalysis>();
        }

        analysis.PublicId = Guid.CreateVersion7(now);
        analysis.Raise(new FileAnalysisPlanned(analysis.PublicId, analysisType, availableAt ?? now, now));
        return Result.Ok(analysis);
    }

    /// <summary>저장된 결과와 실행 정보를 보존한다. 결과 스키마 검증은 완료 시에 수행한다.</summary>
    public static FileAnalysis Reconstitute(
        long id, Guid publicId, long fileId, long spaceId, long mountId, FileAnalysisType analysisType,
        FileAnalysisStatus status, int schemaVersion, string? provider, string? modelVersion, int executionSequence,
        Guid? jobId, string? resultJson, string? errorCode, int attempt, DateTimeOffset createdAt,
        DateTimeOffset? startedAt, DateTimeOffset? completedAt,
        ContentLocation location = default, Guid filePublicId = default)
    {
        if (id < 0 || publicId.Version != 7 || publicId.Variant is < 8 or > 11
            || fileId <= 0 || spaceId <= 0 || mountId <= 0 || !Enum.IsDefined(analysisType)
            || schemaVersion < 1 || executionSequence < 1 || attempt < 0)
        {
            throw new ArgumentException("Invalid file analysis identity, type or execution counters.");
        }

        var hasRequiredState = status switch
        {
            FileAnalysisStatus.Pending => startedAt is null && completedAt is null,
            FileAnalysisStatus.Processing => startedAt.HasValue,
            FileAnalysisStatus.Completed or FileAnalysisStatus.Partial => resultJson is not null && completedAt.HasValue,
            FileAnalysisStatus.Failed => errorCode is not null && completedAt.HasValue,
            _ => false,
        };
        if (!hasRequiredState)
        {
            throw new ArgumentException("Invalid file analysis state.", nameof(status));
        }

        return new FileAnalysis
        {
            Id = id,
            PublicId = publicId,
            Location = location,
            FilePublicId = filePublicId,
            FileId = fileId,
            SpaceId = spaceId,
            MountId = mountId,
            AnalysisType = analysisType,
            Status = status,
            SchemaVersion = schemaVersion,
            Provider = provider,
            ModelVersion = modelVersion,
            ExecutionSequence = executionSequence,
            JobId = jobId,
            ResultJson = resultJson,
            ErrorCode = errorCode,
            Attempt = attempt,
            CreatedAt = createdAt,
            StartedAt = startedAt,
            CompletedAt = completedAt,
        };
    }

    /// <summary>실행에 Worker Job을 연결한다. 실행 점유는 저장 시점에 유즈케이스가 확인한다.</summary>
    public Result Start(Guid jobId, DateTimeOffset now)
    {
        if (Status != FileAnalysisStatus.Pending || !IsValidTransitionTime(now))
        {
            return Result.Fail(InvalidState("Starting requires a pending analysis and a valid transition time."));
        }

        if (jobId == Guid.Empty || (JobId is { } assignedJobId && assignedJobId != jobId))
        {
            return Result.Fail(InvalidState("Starting requires a valid job ID that matches any assigned job."));
        }

        if (Attempt == int.MaxValue)
        {
            return Result.Fail(RetryExhausted());
        }

        Status = FileAnalysisStatus.Processing;
        JobId = jobId;
        Attempt++;
        StartedAt = now;
        return Result.Ok();
    }

    public Result Complete(string? resultJson, DateTimeOffset now) =>
        CompleteWithResult(FileAnalysisStatus.Completed, resultJson, null, now);

    public Result CompletePartial(string? resultJson, string? warningCode, DateTimeOffset now) =>
        CompleteWithResult(FileAnalysisStatus.Partial, resultJson, warningCode, now);

    public Result Fail(string? errorCode, DateTimeOffset now)
    {
        if (!CanFinish(now))
        {
            return Result.Fail(InvalidState("Finishing requires a processing analysis and a valid transition time."));
        }

        var validation = OutcomeCodeValidator.Validate(errorCode ?? string.Empty);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult();
        }

        Finish(FileAnalysisStatus.Failed, null, errorCode, now);
        return Result.Ok();
    }

    /// <summary>스캔이 꺼지기 전에 계획된 검사를 취소 코드와 함께 종료한다.</summary>
    public Result CancelMalwareScan(DateTimeOffset disabledAt, DateTimeOffset now)
    {
        if (AnalysisType != FileAnalysisType.MalwareScan || Status is not (FileAnalysisStatus.Pending or FileAnalysisStatus.Processing)
            || disabledAt.Offset != TimeSpan.Zero || CreatedAt >= disabledAt || now < disabledAt || !IsValidTransitionTime(now))
        {
            return Result.Fail(InvalidState("Only a pending or processing malware scan scheduled before scans were disabled can be cancelled."));
        }

        Finish(FileAnalysisStatus.Failed, null, ErrorCodes.FileAnalysis.ScanDisabled, now);
        return Result.Ok();
    }

    /// <summary>시도 횟수를 이어받는 새 실행을 계획한다. 기존 실행의 상태와 결과는 보존한다.</summary>
    public Result<FileAnalysis> ScheduleRetry(DateTimeOffset now, DateTimeOffset? availableAt = null)
    {
        if (Status is not (FileAnalysisStatus.Partial or FileAnalysisStatus.Failed) || ErrorCode == ErrorCodes.FileAnalysis.ScanDisabled
            || !IsValidTransitionTime(now) || now < CompletedAt)
        {
            return Result.Fail<FileAnalysis>(InvalidState("Retry requires a technical failure or partial result and a valid transition time."));
        }

        if (ExecutionSequence == int.MaxValue || Attempt == int.MaxValue)
        {
            return Result.Fail<FileAnalysis>(RetryExhausted());
        }

        return Create(FileId, SpaceId, MountId, AnalysisType, SchemaVersion, now, ExecutionSequence + 1, Provider, ModelVersion,
            availableAt, Location, FilePublicId)
            .Map(retry =>
            {
                retry.Attempt = Attempt;
                return retry;
            });
    }

    private Result CompleteWithResult(FileAnalysisStatus status, string? resultJson, string? warningCode, DateTimeOffset now)
    {
        if (!CanFinish(now))
        {
            return Result.Fail(InvalidState("Finishing requires a processing analysis and a valid transition time."));
        }

        var resultValidation = ResultValidator.Validate((AnalysisType, SchemaVersion, resultJson));
        if (!resultValidation.IsValid)
        {
            return resultValidation.ToFailureResult();
        }

        if (status == FileAnalysisStatus.Partial)
        {
            var warningValidation = OutcomeCodeValidator.Validate(warningCode ?? string.Empty);
            if (!warningValidation.IsValid)
            {
                return warningValidation.ToFailureResult();
            }
        }

        Finish(status, resultJson, warningCode, now);
        return Result.Ok();
    }

    private void Finish(FileAnalysisStatus status, string? resultJson, string? errorCode, DateTimeOffset now)
    {
        Status = status;
        ResultJson = resultJson;
        ErrorCode = errorCode;
        CompletedAt = now;
        Raise(status switch
        {
            FileAnalysisStatus.Completed => new FileAnalysisCompleted(
                PublicId, Location.SpacePublicId, Location.MountPublicId, FilePublicId, AnalysisType, now),
            FileAnalysisStatus.Partial => new FileAnalysisPartiallyCompleted(
                PublicId, Location.SpacePublicId, Location.MountPublicId, FilePublicId, AnalysisType, errorCode!, now),
            FileAnalysisStatus.Failed => new FileAnalysisFailed(
                PublicId, Location.SpacePublicId, Location.MountPublicId, FilePublicId, AnalysisType, errorCode!, now),
            _ => throw new InvalidOperationException()
        });
    }

    private bool CanFinish(DateTimeOffset now) => Status == FileAnalysisStatus.Processing && IsValidTransitionTime(now);

    private bool IsValidTransitionTime(DateTimeOffset now) =>
        now.Offset == TimeSpan.Zero && now >= CreatedAt && (StartedAt is null || now >= StartedAt);

    private static ContentError InvalidState(string message) => new(ErrorCodes.FileAnalysis.InvalidState, message);

    private static ContentError RetryExhausted() =>
        new(ErrorCodes.FileAnalysis.RetryExhausted, "The file analysis execution counters cannot be advanced.");

    private sealed class CreationValidator : AbstractValidator<FileAnalysis>
    {
        public CreationValidator()
        {
            RuleFor(analysis => analysis.FileId).GreaterThan(0).WithErrorCode(ErrorCodes.Content.InvalidReference);
            RuleFor(analysis => analysis.SpaceId).GreaterThan(0).WithErrorCode(ErrorCodes.Content.InvalidReference);
            RuleFor(analysis => analysis.MountId).GreaterThan(0).WithErrorCode(ErrorCodes.Content.InvalidReference);
            RuleFor(analysis => analysis.AnalysisType).IsInEnum().WithErrorCode(ErrorCodes.FileAnalysis.InvalidState);
            RuleFor(analysis => analysis.SchemaVersion).Must(SupportsSchemaVersion)
                .WithErrorCode(ErrorCodes.FileAnalysis.SchemaInvalid).WithMessage("The analysis result schema version is unsupported.");
            RuleFor(analysis => analysis.ExecutionSequence).GreaterThan(0).WithErrorCode(ErrorCodes.FileAnalysis.InvalidState);
            RuleFor(analysis => analysis.Provider).MaximumLength(100).WithErrorCode(ErrorCodes.FileAnalysis.InvalidState);
            RuleFor(analysis => analysis.ModelVersion).MaximumLength(100).WithErrorCode(ErrorCodes.FileAnalysis.InvalidState);
            RuleFor(analysis => analysis.CreatedAt).Must(now => now.Offset == TimeSpan.Zero && now >= DateTimeOffset.UnixEpoch)
                .WithErrorCode(ErrorCodes.FileAnalysis.InvalidState).WithMessage("Creation time must be UTC and at or after the Unix epoch.");
        }
    }

    private sealed class ErrorCodeValidator : AbstractValidator<string>
    {
        public ErrorCodeValidator()
        {
            RuleFor(code => code)
                .NotEmpty().WithErrorCode(ErrorCodes.FileAnalysis.InvalidState)
                .MaximumLength(100).WithErrorCode(ErrorCodes.FileAnalysis.InvalidState)
                .NotEqual(ErrorCodes.FileAnalysis.ScanDisabled).WithErrorCode(ErrorCodes.FileAnalysis.InvalidState);
        }
    }
}
