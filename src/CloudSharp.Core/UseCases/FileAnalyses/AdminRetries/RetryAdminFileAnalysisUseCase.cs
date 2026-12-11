using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence.FileAnalyses;
using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Core.UseCases.FileAnalyses.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.FileAnalyses.AdminRetries;

public sealed class RetryAdminFileAnalysisUseCase
    : IUseCase<RetryAdminFileAnalysisCommand, AdminFileAnalysisDto>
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

    public RetryAdminFileAnalysisUseCase() { }

    internal RetryAdminFileAnalysisUseCase(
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

    public async Task<Result<AdminFileAnalysisDto>> ExecuteAsync(
        RetryAdminFileAnalysisCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = new RetryAdminFileAnalysisCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return validation.ToFailureResult<AdminFileAnalysisDto>();
        }

        if (AnalysisReader is null || FileAccessReader is null || ScanPolicyReader is null
            || AnalysisWriter is null || FileWriter is null || EventWriter is null || AuditWriter is null
            || UnitOfWork is null || TransactionExecutor is null || Clock is null || Settings is null)
        {
            return Result.Fail<AdminFileAnalysisDto>(CommonError.DependencyUnavailable());
        }

        var workflow = new FileAnalysisManualRetryWorkflow(
            AnalysisReader, FileAccessReader, ScanPolicyReader, AnalysisWriter, FileWriter,
            EventWriter, AuditWriter, UnitOfWork, TransactionExecutor, Clock, Settings);
        var retried = await workflow.ExecuteAsync(
            new FileAnalysisManualRetryEntryPoint(
                ct => AnalysisReader.ReadAsync(command.AnalysisPublicId, ct),
                CheckScopeStatus,
                target => (target.Analysis.SpaceId, target.SpacePublicId),
                command.Admin.Actor,
                command.Reason),
            cancellationToken);
        return retried.IsFailed
            ? Result.Fail<AdminFileAnalysisDto>(retried.Errors)
            : Result.Ok(ToDto(retried.Value));
    }

    /// <summary>보관된 Space·Mount는 허용하고, 삭제 중이거나 삭제된 Space만 막는다.</summary>
    private static Result CheckScopeStatus(FileAccessReadSnapshot access) =>
        access.SpaceStatus is SpaceStatus.Deleting or SpaceStatus.Deleted
            ? Result.Fail(FileAnalysisManualRetryWorkflow.NotEligible())
            : Result.Ok();

    private static AdminFileAnalysisDto ToDto(FileAnalysisManualRetryResult retried)
    {
        var analysis = retried.Analysis;
        return new AdminFileAnalysisDto(
            analysis.PublicId,
            analysis.AnalysisType,
            analysis.Status,
            analysis.ErrorCode,
            analysis.Attempt,
            analysis.ExecutionSequence,
            retried.File.PublicId,
            retried.File.Name,
            analysis.CreatedAt,
            analysis.CompletedAt,
            retried.Target.SpacePublicId,
            retried.Target.MountPublicId,
            analysis.Provider,
            analysis.ModelVersion);
    }
}
