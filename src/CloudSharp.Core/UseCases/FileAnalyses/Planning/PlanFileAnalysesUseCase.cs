using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence.FileAnalyses;
using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.UseCases.FileAnalyses.Dtos;
using FluentResults;
using ContentFile = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Core.UseCases.FileAnalyses.Planning;

public sealed class PlanFileAnalysesUseCase : IUseCase<PlanFileAnalysesCommand, PlanFileAnalysesResultDto>
{
    private IAdminFileReader AdminFileReader { get; } = null!;
    private IFileAccessReader FileAccessReader { get; } = null!;
    private IFileAnalysisReader AnalysisReader { get; } = null!;
    private IMalwareScanPolicyReader ScanPolicyReader { get; } = null!;
    private IFileAnalysisWriter AnalysisWriter { get; } = null!;
    private IFileWriter FileWriter { get; } = null!;
    private IFileAnalysisEventWriter EventWriter { get; } = null!;
    private IUnitOfWork UnitOfWork { get; } = null!;
    private ITransactionExecutor TransactionExecutor { get; } = null!;
    private IClock Clock { get; } = null!;
    private FileAnalysisWorkerSettings Settings { get; } = null!;

    public PlanFileAnalysesUseCase() { }

    internal PlanFileAnalysesUseCase(
        IAdminFileReader adminFileReader,
        IFileAccessReader fileAccessReader,
        IFileAnalysisReader analysisReader,
        IMalwareScanPolicyReader scanPolicyReader,
        IFileAnalysisWriter analysisWriter,
        IFileWriter fileWriter,
        IFileAnalysisEventWriter eventWriter,
        IUnitOfWork unitOfWork,
        ITransactionExecutor transactionExecutor,
        IClock clock,
        FileAnalysisWorkerSettings settings)
    {
        AdminFileReader = adminFileReader;
        FileAccessReader = fileAccessReader;
        AnalysisReader = analysisReader;
        ScanPolicyReader = scanPolicyReader;
        AnalysisWriter = analysisWriter;
        FileWriter = fileWriter;
        EventWriter = eventWriter;
        UnitOfWork = unitOfWork;
        TransactionExecutor = transactionExecutor;
        Clock = clock;
        Settings = settings;
    }
    public async Task<Result<PlanFileAnalysesResultDto>> ExecuteAsync(
        PlanFileAnalysesCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = new PlanFileAnalysesCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<PlanFileAnalysesResultDto>();
        }

        if (AdminFileReader is null || FileAccessReader is null || AnalysisReader is null || ScanPolicyReader is null
            || AnalysisWriter is null || FileWriter is null || EventWriter is null || UnitOfWork is null
            || TransactionExecutor is null || Clock is null || Settings is null)
        {
            return Result.Fail<PlanFileAnalysesResultDto>(CommonError.DependencyUnavailable());
        }

        var fileResult = await AdminFileReader.FindByPublicIdAsync(command.FilePublicId, cancellationToken);
        if (fileResult.IsFailed)
        {
            return Result.Fail<PlanFileAnalysesResultDto>(fileResult.Errors);
        }

        if (fileResult.Value is not { } identified)
        {
            return Empty();
        }

        var accessResult = await FileAccessReader.FindByIdAsync(identified.File.Id, cancellationToken);
        if (accessResult.IsFailed)
        {
            return Result.Fail<PlanFileAnalysesResultDto>(accessResult.Errors);
        }

        if (accessResult.Value is not { } access
            || access.File.LifecycleStatus is ContentLifecycleStatus.Purging or ContentLifecycleStatus.Purged
            || access.SpaceStatus is SpaceStatus.Deleting or SpaceStatus.Deleted)
        {
            return Empty();
        }

        var historyResult = await AnalysisReader.ReadExistingTypesAsync(access.File.Id, cancellationToken);
        if (historyResult.IsFailed)
        {
            return Result.Fail<PlanFileAnalysesResultDto>(historyResult.Errors);
        }

        var file = access.File;
        var now = Clock.UtcNow;
        var analyses = new List<FileAnalysis>();
        var malwareScanSkipped = false;
        if (!historyResult.Value.Contains(FileAnalysisType.MalwareScan) && file.ScanStatus == FileScanStatus.Pending)
        {
            var policyResult = await ScanPolicyReader.ReadAsync(cancellationToken);
            if (policyResult.IsFailed)
            {
                return Result.Fail<PlanFileAnalysesResultDto>(policyResult.Errors);
            }

            if (policyResult.Value.Enabled)
            {
                var created = CreateAnalysis(file, FileAnalysisType.MalwareScan, now);
                if (created.IsFailed)
                {
                    return Result.Fail<PlanFileAnalysesResultDto>(created.Errors);
                }

                analyses.Add(created.Value);
            }
            else
            {
                var skipped = file.SkipScan(now);
                if (skipped.IsFailed)
                {
                    return Result.Fail<PlanFileAnalysesResultDto>(skipped.Errors);
                }

                malwareScanSkipped = true;
            }
        }

        if (!historyResult.Value.Contains(FileAnalysisType.Metadata))
        {
            var created = CreateAnalysis(file, FileAnalysisType.Metadata, now);
            if (created.IsFailed)
            {
                return Result.Fail<PlanFileAnalysesResultDto>(created.Errors);
            }

            analyses.Add(created.Value);
        }

        if (analyses.Count == 0 && !malwareScanSkipped)
        {
            return Empty();
        }

        var expectedVersion = file.Version - (malwareScanSkipped ? 1 : 0);
        var plannedTypes = analyses.Select(analysis => analysis.AnalysisType).ToArray();
        var writeResult = await TransactionExecutor.ExecuteAsync(
            async ct =>
            {
                foreach (var analysis in analyses)
                {
                    var added = await AnalysisWriter.AddAsync(analysis, ct);
                    if (added.IsFailed)
                    {
                        return added;
                    }

                    var planned = await EventWriter.AddPlannedAsync(analysis.PublicId, analysis.AnalysisType, now, ct);
                    if (planned.IsFailed)
                    {
                        return planned;
                    }
                }

                if (malwareScanSkipped)
                {
                    var updated = await FileWriter.UpdateAsync(file, expectedVersion, ct);
                    if (updated.IsFailed)
                    {
                        return updated;
                    }
                }

                var saved = await UnitOfWork.SaveChangesAsync(ct);
                return saved.IsFailed ? Result.Fail(saved.Errors) : Result.Ok();
            },
            cancellationToken: cancellationToken);
        return writeResult.IsFailed
            ? Result.Fail<PlanFileAnalysesResultDto>(writeResult.Errors)
            : Result.Ok(new PlanFileAnalysesResultDto(plannedTypes, malwareScanSkipped));
    }

    private Result<FileAnalysis> CreateAnalysis(
        ContentFile file,
        FileAnalysisType analysisType,
        DateTimeOffset now)
    {
        var executor = Settings.Executors[analysisType];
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

    private static Result<PlanFileAnalysesResultDto> Empty() =>
        Result.Ok(new PlanFileAnalysesResultDto([], false));
}
