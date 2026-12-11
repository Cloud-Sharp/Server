using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence.FileAnalyses;
using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Actors;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.UseCases.FileAnalyses.Execution;
using CloudSharp.Core.UseCases.FileAnalyses.MalwareRescanPlanning;
using FluentResults;
using ContentFile = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Core.UseCases.FileAnalyses;

/// <summary>FA-06·08이 서로 다르게 정하는 대상 조회 범위, Space·Mount 상태 확인과 감사 값이다.</summary>
internal sealed record FileAnalysisManualRetryEntryPoint(
    Func<CancellationToken, Task<Result<FileAnalysisReadSnapshot?>>> ReadTargetAsync,
    Func<FileAccessReadSnapshot, Result> CheckScopeStatus,
    Func<FileAnalysisReadSnapshot, (long SpaceId, Guid SpacePublicId)> SelectAuditSpace,
    CurrentActor Actor,
    string? Reason);

/// <summary>커밋한 새 실행과, 그 시도에서 읽은 대상 실행·파일이다.</summary>
internal sealed record FileAnalysisManualRetryResult(
    FileAnalysisReadSnapshot Target,
    ContentFile File,
    FileAnalysis Analysis);

/// <summary>
/// FA-06·08의 수동 재시도 흐름이다. 대상의 적격 여부를 확인해 새 실행을 계획한 뒤 재검사 파일, 새 실행,
/// 이벤트, 감사를 한 트랜잭션에 저장한다. 재검사의 파일 버전이 충돌하면 조회부터 한 번 다시 처리한다.
/// </summary>
internal sealed class FileAnalysisManualRetryWorkflow(
    IFileAnalysisReader analysisReader,
    IFileAccessReader fileAccessReader,
    IMalwareScanPolicyReader scanPolicyReader,
    IFileAnalysisWriter analysisWriter,
    IFileWriter fileWriter,
    IFileAnalysisEventWriter eventWriter,
    IFileAnalysisAuditWriter auditWriter,
    IUnitOfWork unitOfWork,
    ITransactionExecutor transactionExecutor,
    IClock clock,
    FileAnalysisWorkerSettings settings)
{
    internal static ContentError NotEligible() =>
        new(ErrorCodes.FileAnalysis.InvalidState, "The analysis is not eligible for a manual retry.");

    internal async Task<Result<FileAnalysisManualRetryResult>> ExecuteAsync(
        FileAnalysisManualRetryEntryPoint entryPoint,
        CancellationToken cancellationToken)
    {
        for (var attemptNumber = 0; attemptNumber < 2; attemptNumber++)
        {
            var prepared = await PrepareAsync(entryPoint, cancellationToken);
            if (prepared.IsFailed)
            {
                return Result.Fail<FileAnalysisManualRetryResult>(prepared.Errors);
            }

            var attempt = prepared.Value;
            var written = await transactionExecutor.ExecuteAsync(
                ct => CommitAsync(entryPoint, attempt, ct),
                cancellationToken: cancellationToken);
            if (written.IsSuccess)
            {
                return Result.Ok(new FileAnalysisManualRetryResult(attempt.Target, attempt.File, attempt.Analysis));
            }

            if (attempt.Analysis.AnalysisType != FileAnalysisType.MalwareScan
                || !FileAnalysisExecutionPolicy.HasCode(written.Errors, ErrorCodes.Common.PreconditionFailed))
            {
                return Result.Fail<FileAnalysisManualRetryResult>(written.Errors);
            }
        }

        return Result.Fail<FileAnalysisManualRetryResult>(CommonError.RequestConflict());
    }

    private async Task<Result<RetryAttempt>> PrepareAsync(
        FileAnalysisManualRetryEntryPoint entryPoint,
        CancellationToken cancellationToken)
    {
        var targetResult = await entryPoint.ReadTargetAsync(cancellationToken);
        if (targetResult.IsFailed)
        {
            return Result.Fail<RetryAttempt>(targetResult.Errors);
        }

        if (targetResult.Value is not { } target)
        {
            return Result.Fail<RetryAttempt>(CommonError.ResourceNotFound());
        }

        var previous = target.Analysis;
        var fileResult = await fileAccessReader.FindByIdAsync(previous.FileId, cancellationToken);
        if (fileResult.IsFailed)
        {
            return Result.Fail<RetryAttempt>(fileResult.Errors);
        }

        if (fileResult.Value is not { } access
            || access.File.Id != previous.FileId
            || access.File.MountId != previous.MountId
            || access.File.SpaceId != previous.SpaceId
            || access.File.LifecycleStatus is ContentLifecycleStatus.Purging or ContentLifecycleStatus.Purged)
        {
            return Result.Fail<RetryAttempt>(CommonError.ResourceNotFound());
        }

        var scope = entryPoint.CheckScopeStatus(access);
        if (scope.IsFailed)
        {
            return Result.Fail<RetryAttempt>(scope.Errors);
        }

        var latestResult = await analysisReader.FindLatestAsync(
            previous.FileId,
            previous.AnalysisType,
            cancellationToken);
        if (latestResult.IsFailed)
        {
            return Result.Fail<RetryAttempt>(latestResult.Errors);
        }

        if (latestResult.Value is not { } latest
            || latest.PublicId != previous.PublicId
            || previous.Status is not (FileAnalysisStatus.Failed or FileAnalysisStatus.Partial)
            || previous.ErrorCode is ErrorCodes.FileAnalysis.ScanDisabled or ErrorCodes.FileAnalysis.TargetUnavailable
            || latest.ExecutionSequence == int.MaxValue)
        {
            return Result.Fail<RetryAttempt>(NotEligible());
        }

        var file = access.File;
        if (previous.AnalysisType == FileAnalysisType.MalwareScan)
        {
            var policyResult = await scanPolicyReader.ReadAsync(cancellationToken);
            if (policyResult.IsFailed)
            {
                return Result.Fail<RetryAttempt>(policyResult.Errors);
            }

            if (!policyResult.Value.Enabled)
            {
                return Result.Fail<RetryAttempt>(new ContentError(
                    ErrorCodes.FileAnalysis.ScanDisabled,
                    "Malware scanning is disabled."));
            }

            if (file.ScanStatus != FileScanStatus.Failed)
            {
                return Result.Fail<RetryAttempt>(new ContentError(
                    ErrorCodes.File.InvalidStatus,
                    "Only a technically failed scan can be rescanned."));
            }
        }

        var executor = settings.Executors[previous.AnalysisType];
        var now = clock.UtcNow;
        var created = FileAnalysis.Create(
            file.Id,
            file.SpaceId,
            file.MountId,
            previous.AnalysisType,
            executor.SchemaVersion,
            now,
            latest.ExecutionSequence + 1,
            provider: executor.Provider,
            modelVersion: executor.ModelVersion);
        if (created.IsFailed)
        {
            return Result.Fail<RetryAttempt>(created.Errors);
        }

        return Result.Ok(new RetryAttempt(target, file, file.Version, created.Value, now));
    }

    private async Task<Result> CommitAsync(
        FileAnalysisManualRetryEntryPoint entryPoint,
        RetryAttempt attempt,
        CancellationToken cancellationToken)
    {
        if (attempt.Analysis.AnalysisType == FileAnalysisType.MalwareScan)
        {
            var rescanned = await StartMalwareRescanStep.ExecuteAsync(
                attempt.File,
                attempt.ObservedFileVersion,
                attempt.Now,
                fileWriter,
                cancellationToken);
            if (rescanned.IsFailed)
            {
                return rescanned;
            }
        }

        var added = await analysisWriter.AddAsync(attempt.Analysis, cancellationToken);
        if (added.IsFailed)
        {
            return added;
        }

        var planned = await eventWriter.AddPlannedAsync(
            attempt.Analysis.PublicId,
            attempt.Analysis.AnalysisType,
            attempt.Now,
            cancellationToken);
        if (planned.IsFailed)
        {
            return planned;
        }

        var (spaceId, spacePublicId) = entryPoint.SelectAuditSpace(attempt.Target);
        var audited = await auditWriter.RecordRetryAsync(
            new FileAnalysisRetryAudit(
                attempt.Target.Analysis.PublicId,
                attempt.Analysis.PublicId,
                spaceId,
                spacePublicId,
                entryPoint.Actor,
                entryPoint.Reason),
            cancellationToken);
        if (audited.IsFailed)
        {
            return audited;
        }

        var saved = await unitOfWork.SaveChangesAsync(cancellationToken);
        return saved.IsFailed ? Result.Fail(saved.Errors) : Result.Ok();
    }

    private sealed record RetryAttempt(
        FileAnalysisReadSnapshot Target,
        ContentFile File,
        long ObservedFileVersion,
        FileAnalysis Analysis,
        DateTimeOffset Now);
}
