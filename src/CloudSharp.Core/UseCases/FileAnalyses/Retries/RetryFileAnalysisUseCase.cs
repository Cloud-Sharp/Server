using CloudSharp.Core.Abstractions.Observability;
using CloudSharp.Core.Abstractions.Persistence.Contents;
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
    private IContentTreeLock TreeLock { get; }
    private IFileAnalysisReader AnalysisReader { get; }
    private IFileAccessReader FileAccessReader { get; }
    private IMalwareScanPolicyReader ScanPolicyReader { get; }
    private IFileAnalysisWriter AnalysisWriter { get; }
    private IFileWriter FileWriter { get; }
    private IFileAnalysisAuditWriter AuditWriter { get; }
    private IFileAnalysisAuditAlerts AuditAlerts { get; }
    private IUnitOfWork UnitOfWork { get; }
    private ITransactionExecutor TransactionExecutor { get; }
    private IClock Clock { get; }
    private FileAnalysisWorkerSettings Settings { get; }

    public RetryFileAnalysisUseCase(
        IContentTreeLock treeLock,
        IFileAnalysisReader analysisReader,
        IFileAccessReader fileAccessReader,
        IMalwareScanPolicyReader scanPolicyReader,
        IFileAnalysisWriter analysisWriter,
        IFileWriter fileWriter,
        IFileAnalysisAuditWriter auditWriter,
        IFileAnalysisAuditAlerts auditAlerts,
        IUnitOfWork unitOfWork,
        ITransactionExecutor transactionExecutor,
        IClock clock,
        FileAnalysisWorkerSettings settings)
    {
        TreeLock = treeLock;
        AnalysisReader = analysisReader;
        FileAccessReader = fileAccessReader;
        ScanPolicyReader = scanPolicyReader;
        AnalysisWriter = analysisWriter;
        FileWriter = fileWriter;
        AuditWriter = auditWriter;
        AuditAlerts = auditAlerts;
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

        var actor = command.Mount.Space.Actor
            ?? throw new InvalidOperationException("The authorized space context does not contain a verified actor.");
        var workflow = new FileAnalysisManualRetryWorkflow(
            AnalysisReader, FileAccessReader, ScanPolicyReader, AnalysisWriter, FileWriter,
            AuditWriter, AuditAlerts, UnitOfWork, TransactionExecutor, Clock, Settings);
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

    /// <summary>
    /// 재시도가 끝날 때까지 보관되지 않도록 인가된 Mount를 먼저 공유 잠금한 뒤 그 Mount의 실행을 읽는다.
    /// 다른 Mount·Space의 실행은 없는 실행과 같게 취급한다.
    /// </summary>
    private async Task<Result<FileAnalysisReadSnapshot?>> ReadMountTargetAsync(
        RetryFileAnalysisCommand command,
        CancellationToken cancellationToken)
    {
        var locked = await TreeLock.AcquireAsync(
            command.Mount.MountId, ContentTreeLockMode.Shared, cancellationToken);
        if (locked.IsFailed)
        {
            return Result.Fail<FileAnalysisReadSnapshot?>(locked.Errors);
        }

        if (locked.Value is not { } mount || mount.SpaceId != command.Mount.Space.SpaceId)
        {
            return Result.Ok<FileAnalysisReadSnapshot?>(null);
        }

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
