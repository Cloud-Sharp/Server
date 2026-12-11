using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence.FileAnalyses;
using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.UseCases.FileAnalyses.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.FileAnalyses.Retries;

public sealed class RetryFileAnalysisUseCase : IUseCase<RetryFileAnalysisCommand, FileAnalysisDto>
{
    private IFileAnalysisReader AnalysisReader { get; } = null!;
    private IFileAccessReader FileAccessReader { get; } = null!;
    private IMalwareScanPolicyReader ScanPolicyReader { get; } = null!;
    private IFileAnalysisWriter AnalysisWriter { get; } = null!;
    private IFileWriter FileWriter { get; } = null!;
    private IFileAnalysisEventWriter EventWriter { get; } = null!;
    private IFileAnalysisAuditWriter AuditWriter { get; } = null!;
    private IUnitOfWork UnitOfWork { get; } = null!;
    private ITransactionExecutor TransactionExecutor { get; } = null!;
    private IClock Clock { get; } = null!;
    private FileAnalysisWorkerSettings Settings { get; } = null!;

    public RetryFileAnalysisUseCase() { }

    internal RetryFileAnalysisUseCase(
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
        AnalysisReader = analysisReader;
        FileAccessReader = fileAccessReader;
        ScanPolicyReader = scanPolicyReader;
        AnalysisWriter = analysisWriter;
        FileWriter = fileWriter;
        EventWriter = eventWriter;
        AuditWriter = auditWriter;
        UnitOfWork = unitOfWork;
        TransactionExecutor = transactionExecutor;
        Clock = clock;
        Settings = settings;
    }

    public async Task<Result<FileAnalysisDto>> ExecuteAsync(
        RetryFileAnalysisCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = new RetryFileAnalysisCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<FileAnalysisDto>();
        }

        if (AnalysisReader is null || FileAccessReader is null || ScanPolicyReader is null
            || AnalysisWriter is null || FileWriter is null || EventWriter is null || AuditWriter is null
            || UnitOfWork is null || TransactionExecutor is null || Clock is null || Settings is null)
        {
            return Result.Fail<FileAnalysisDto>(CommonError.DependencyUnavailable());
        }

        var actor = command.Mount.Space.Actor
            ?? throw new InvalidOperationException("The authorized space context does not contain a verified actor.");
        var workflow = new FileAnalysisManualRetryWorkflow(
            AnalysisReader, FileAccessReader, ScanPolicyReader, AnalysisWriter, FileWriter,
            EventWriter, AuditWriter, UnitOfWork, TransactionExecutor, Clock, Settings);
        var retried = await workflow.ExecuteAsync(
            new FileAnalysisManualRetryEntryPoint(
                ct => ReadMountTargetAsync(command, ct),
                CheckScopeStatus,
                _ => (command.Mount.Space.SpaceId, command.Mount.Space.SpacePublicId),
                actor,
                Reason: null),
            cancellationToken);
        return retried.IsFailed
            ? Result.Fail<FileAnalysisDto>(retried.Errors)
            : Result.Ok(ToDto(retried.Value));
    }

    /// <summary>다른 Mount·Space의 실행은 없는 실행과 같게 취급한다.</summary>
    private async Task<Result<FileAnalysisReadSnapshot?>> ReadMountTargetAsync(
        RetryFileAnalysisCommand command,
        CancellationToken cancellationToken)
    {
        var result = await AnalysisReader.ReadAsync(
            command.Mount.MountId,
            command.AnalysisPublicId,
            cancellationToken);
        var outOfScope = result.IsSuccess
            && result.Value?.Analysis is { } analysis
            && (analysis.MountId != command.Mount.MountId || analysis.SpaceId != command.Mount.Space.SpaceId);
        return outOfScope ? Result.Ok<FileAnalysisReadSnapshot?>(null) : result;
    }

    private static Result CheckScopeStatus(FileAccessReadSnapshot access)
    {
        if (access.SpaceStatus is SpaceStatus.Deleting or SpaceStatus.Deleted)
        {
            return Result.Fail(CommonError.ResourceNotFound());
        }

        if (access.SpaceStatus == SpaceStatus.Archived)
        {
            return Result.Fail(new ContentError(ErrorCodes.Space.Archived, "Space is archived."));
        }

        return access.MountStatus == MountStatus.Archived
            ? Result.Fail(new ContentError(ErrorCodes.Mount.Archived, "Mount is archived."))
            : Result.Ok();
    }

    private static FileAnalysisDto ToDto(FileAnalysisManualRetryResult retried)
    {
        var analysis = retried.Analysis;
        return new FileAnalysisDto(
            analysis.PublicId,
            analysis.AnalysisType,
            analysis.Status,
            analysis.ErrorCode,
            analysis.Attempt,
            analysis.ExecutionSequence,
            retried.File.PublicId,
            retried.File.Name,
            analysis.CreatedAt,
            analysis.CompletedAt);
    }
}
