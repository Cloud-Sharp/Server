using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence.FileAnalyses;
using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Results;
using CloudSharp.Core.Common.Time;
using CloudSharp.Core.UseCases.FileAnalyses.Dtos;
using CloudSharp.Core.UseCases.FileAnalyses.Planning;
using FluentResults;

namespace CloudSharp.Core.UseCases.FileAnalyses.Recoveries;

public sealed class RecoverFileAnalysesUseCase : IUseCase<RecoverFileAnalysesCommand, RecoverFileAnalysesResultDto>
{
    private IFileAnalysisMaintenanceReader MaintenanceReader { get; } = null!;
    private IFileAnalysisWriter AnalysisWriter { get; } = null!;
    private IFileWriter FileWriter { get; } = null!;
    private IFileAccessReader FileAccessReader { get; } = null!;
    private IFileAnalysisEventWriter EventWriter { get; } = null!;
    private IFileScanEventWriter ScanEventWriter { get; } = null!;
    private IUseCase<PlanFileAnalysesCommand, PlanFileAnalysesResultDto> Planner { get; } = null!;
    private IUnitOfWork UnitOfWork { get; } = null!;
    private ITransactionExecutor TransactionExecutor { get; } = null!;
    private IClock Clock { get; } = null!;
    private FileAnalysisWorkerSettings Settings { get; } = null!;

    public RecoverFileAnalysesUseCase() { }

    internal RecoverFileAnalysesUseCase(
        IFileAnalysisMaintenanceReader maintenanceReader,
        IFileAnalysisWriter analysisWriter,
        IFileWriter fileWriter,
        IFileAccessReader fileAccessReader,
        IFileAnalysisEventWriter eventWriter,
        IFileScanEventWriter scanEventWriter,
        IUseCase<PlanFileAnalysesCommand, PlanFileAnalysesResultDto> planner,
        IUnitOfWork unitOfWork,
        ITransactionExecutor transactionExecutor,
        IClock clock,
        FileAnalysisWorkerSettings settings)
    {
        MaintenanceReader = maintenanceReader;
        AnalysisWriter = analysisWriter;
        FileWriter = fileWriter;
        FileAccessReader = fileAccessReader;
        EventWriter = eventWriter;
        ScanEventWriter = scanEventWriter;
        Planner = planner;
        UnitOfWork = unitOfWork;
        TransactionExecutor = transactionExecutor;
        Clock = clock;
        Settings = settings;
    }
    public Task<Result<RecoverFileAnalysesResultDto>> ExecuteAsync(
        RecoverFileAnalysesCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = new RecoverFileAnalysesCommandValidator().Validate(command);
        if (!validation.IsValid)
        {
            return Task.FromResult(validation.ToFailureResult<RecoverFileAnalysesResultDto>());
        }

        throw new NotImplementedException();
    }
}
