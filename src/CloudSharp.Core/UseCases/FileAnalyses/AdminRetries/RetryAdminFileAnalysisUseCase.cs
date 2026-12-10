using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence.FileAnalyses;
using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Common.Time;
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
    public Task<Result<AdminFileAnalysisDto>> ExecuteAsync(
        RetryAdminFileAnalysisCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = new RetryAdminFileAnalysisCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<AdminFileAnalysisDto>());
        }

        throw new NotImplementedException();
    }
}
