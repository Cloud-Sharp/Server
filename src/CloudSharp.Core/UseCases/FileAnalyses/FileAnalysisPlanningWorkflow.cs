using CloudSharp.Core.Abstractions.Persistence.FileAnalyses;
using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.Domain.Spaces;
using FluentResults;
using ContentFile = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Core.UseCases.FileAnalyses;

/// <summary>파일 한 건에 등록할 유형별 첫 실행과, 스캔이 꺼져 있을 때 함께 저장할 파일이다.</summary>
internal sealed record FileAnalysisPlan(
    ContentFile File,
    long ObservedFileVersion,
    IReadOnlyList<FileAnalysis> Analyses,
    bool MalwareScanSkipped);

/// <summary>
/// FA-01·03의 첫 분석 계획 흐름이다. 트랜잭션은 호출하는 유즈케이스가 연다. FA-01은 저장만 묶고,
/// FA-03은 RP-67의 파일 잠금을 보유한 트랜잭션에서 준비와 저장을 모두 실행한다.
/// </summary>
internal sealed class FileAnalysisPlanningWorkflow(
    IAdminFileReader adminFileReader,
    IFileAccessReader fileAccessReader,
    IFileAnalysisReader analysisReader,
    IMalwareScanPolicyReader scanPolicyReader,
    IFileAnalysisWriter analysisWriter,
    IFileWriter fileWriter,
    IUnitOfWork unitOfWork,
    IClock clock,
    FileAnalysisWorkerSettings settings)
{
    /// <returns>대상 파일이 없거나 새로 저장할 것이 없으면 <c>null</c>이다.</returns>
    internal async Task<Result<FileAnalysisPlan?>> PrepareAsync(
        Guid filePublicId,
        CancellationToken cancellationToken)
    {
        var fileResult = await adminFileReader.FindByPublicIdAsync(filePublicId, cancellationToken);
        if (fileResult.IsFailed)
        {
            return Result.Fail<FileAnalysisPlan?>(fileResult.Errors);
        }

        if (fileResult.Value is not { } identified)
        {
            return Result.Ok<FileAnalysisPlan?>(null);
        }

        var accessResult = await fileAccessReader.FindByIdAsync(identified.File.Id, cancellationToken);
        if (accessResult.IsFailed)
        {
            return Result.Fail<FileAnalysisPlan?>(accessResult.Errors);
        }

        if (accessResult.Value is not { } access
            || access.File.LifecycleStatus is ContentLifecycleStatus.Purging or ContentLifecycleStatus.Purged
            || access.SpaceStatus is SpaceStatus.Deleting or SpaceStatus.Deleted)
        {
            return Result.Ok<FileAnalysisPlan?>(null);
        }

        var historyResult = await analysisReader.ReadExistingTypesAsync(access.File.Id, cancellationToken);
        if (historyResult.IsFailed)
        {
            return Result.Fail<FileAnalysisPlan?>(historyResult.Errors);
        }

        var file = access.File;
        var observedVersion = file.Version;
        var now = clock.UtcNow;
        var analyses = new List<FileAnalysis>();
        var malwareScanSkipped = false;
        if (!historyResult.Value.Contains(FileAnalysisType.MalwareScan) && file.ScanStatus == FileScanStatus.Pending)
        {
            var policyResult = await scanPolicyReader.ReadAsync(cancellationToken);
            if (policyResult.IsFailed)
            {
                return Result.Fail<FileAnalysisPlan?>(policyResult.Errors);
            }

            if (policyResult.Value.Enabled)
            {
                var created = CreateAnalysis(file, FileAnalysisType.MalwareScan, now);
                if (created.IsFailed)
                {
                    return Result.Fail<FileAnalysisPlan?>(created.Errors);
                }

                analyses.Add(created.Value);
            }
            else
            {
                var skipped = file.SkipScan(now);
                if (skipped.IsFailed)
                {
                    return Result.Fail<FileAnalysisPlan?>(skipped.Errors);
                }

                malwareScanSkipped = true;
            }
        }

        if (!historyResult.Value.Contains(FileAnalysisType.Metadata))
        {
            var created = CreateAnalysis(file, FileAnalysisType.Metadata, now);
            if (created.IsFailed)
            {
                return Result.Fail<FileAnalysisPlan?>(created.Errors);
            }

            analyses.Add(created.Value);
        }

        return Result.Ok<FileAnalysisPlan?>(analyses.Count == 0 && !malwareScanSkipped
            ? null
            : new FileAnalysisPlan(file, observedVersion, analyses, malwareScanSkipped));
    }

    /// <summary>호출자가 연 트랜잭션에서 계획한 실행과 파일 변경을 저장한다. 커밋은 호출자가 한다.</summary>
    internal async Task<Result> SaveAsync(FileAnalysisPlan plan, CancellationToken cancellationToken)
    {
        foreach (var analysis in plan.Analyses)
        {
            var added = await analysisWriter.AddAsync(analysis, cancellationToken);
            if (added.IsFailed)
            {
                return added;
            }
        }

        if (plan.MalwareScanSkipped)
        {
            var updated = await fileWriter.UpdateAsync(plan.File, plan.ObservedFileVersion, cancellationToken);
            if (updated.IsFailed)
            {
                return updated;
            }
        }

        var saved = await unitOfWork.SaveChangesAsync(cancellationToken);
        return saved.IsFailed ? Result.Fail(saved.Errors) : Result.Ok();
    }

    private Result<FileAnalysis> CreateAnalysis(
        ContentFile file,
        FileAnalysisType analysisType,
        DateTimeOffset now)
    {
        var executor = settings.Executors[analysisType];
        return FileAnalysis.Create(
            file.Id,
            file.SpaceId,
            file.MountId,
            analysisType,
            executor.SchemaVersion,
            now,
            provider: executor.Provider,
            modelVersion: executor.ModelVersion);
    }
}
