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
    private FileAnalysisPlanningWorkflow PlanningWorkflow { get; }
    private ITransactionExecutor TransactionExecutor { get; }

    public PlanFileAnalysesUseCase(
        IAdminFileReader adminFileReader,
        IFileAccessReader fileAccessReader,
        IFileAnalysisReader analysisReader,
        IMalwareScanPolicyReader scanPolicyReader,
        IFileAnalysisWriter analysisWriter,
        IFileWriter fileWriter,
        IUnitOfWork unitOfWork,
        ITransactionExecutor transactionExecutor,
        IClock clock,
        FileAnalysisWorkerSettings settings)
    {
        PlanningWorkflow = new FileAnalysisPlanningWorkflow(
            adminFileReader, fileAccessReader, analysisReader, scanPolicyReader,
            analysisWriter, fileWriter, unitOfWork, clock, settings);
        TransactionExecutor = transactionExecutor;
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

        var prepared = await PlanningWorkflow.PrepareAsync(command.FilePublicId, cancellationToken);
        if (prepared.IsFailed)
        {
            return Result.Fail<PlanFileAnalysesResultDto>(prepared.Errors);
        }

        if (prepared.Value is not { } plan)
        {
            return Result.Ok(new PlanFileAnalysesResultDto([], false));
        }

        var saved = await TransactionExecutor.ExecuteAsync(
            ct => PlanningWorkflow.SaveAsync(plan, ct),
            cancellationToken: cancellationToken);
        return saved.IsFailed
            ? Result.Fail<PlanFileAnalysesResultDto>(saved.Errors)
            : Result.Ok(new PlanFileAnalysesResultDto(
                plan.Analyses.Select(analysis => analysis.AnalysisType).ToArray(), plan.MalwareScanSkipped));
    }
}
