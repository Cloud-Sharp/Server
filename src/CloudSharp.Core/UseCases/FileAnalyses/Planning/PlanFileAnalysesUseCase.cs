using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence.FileAnalyses;
using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.UseCases.FileAnalyses.Dtos;
using FluentResults;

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
    public Task<Result<PlanFileAnalysesResultDto>> ExecuteAsync(
        PlanFileAnalysesCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = new PlanFileAnalysesCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<PlanFileAnalysesResultDto>());
        }

        throw new NotImplementedException();
    }
}
