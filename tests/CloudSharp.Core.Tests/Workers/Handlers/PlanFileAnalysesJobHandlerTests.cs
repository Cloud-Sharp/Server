using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.Tests.UseCases.Workers;
using CloudSharp.Core.UseCases.FileAnalyses.Dtos;
using CloudSharp.Core.UseCases.FileAnalyses.Planning;
using CloudSharp.Core.Workers;
using CloudSharp.Core.Workers.Handlers;
using FluentResults;
using NUnit.Framework;
using static CloudSharp.Core.Tests.UseCases.Workers.WorkerJobTestData;

namespace CloudSharp.Core.Tests.Workers.Handlers;

[TestFixture]
public sealed class PlanFileAnalysesJobHandlerTests
{
    private static readonly Result<PlanFileAnalysesResultDto> Nothing =
        Result.Ok(new PlanFileAnalysesResultDto([], false));

    private static readonly Result<PlanFileAnalysesResultDto> Planned =
        Result.Ok(new PlanFileAnalysesResultDto([FileAnalysisType.MalwareScan, FileAnalysisType.Metadata], false));

    private static IEnumerable<TestCaseData> CompletedPlans()
    {
        yield return new TestCaseData(Planned).SetName("Types were planned");
        yield return new TestCaseData(Nothing).SetName("File is missing or already planned");
    }

    [TestCaseSource(nameof(CompletedPlans))]
    [Property("CaseId", "FA-01-JOB-01")]
    public async Task HandleAsync_ShouldPlanTheCreatedFileOnce(Result<PlanFileAnalysesResultDto> planned)
    {
        var planning = new RecordingUseCase<PlanFileAnalysesCommand, PlanFileAnalysesResultDto>(planned);
        var message = FileCreated();

        var result = await new PlanFileAnalysesJobHandler(planning).HandleAsync(Context, message);

        Assert.That(result.Value, Is.EqualTo(new JobOutcome.Succeeded()));
        Assert.That(planning.Calls.Select(call => call.Input),
            Is.EqualTo(new[] { new PlanFileAnalysesCommand(message.AggregatePublicId!.Value) }));
    }

    [TestCase(ErrorCodes.FileAnalysis.InvalidState)]
    [TestCase(ErrorCodes.Common.PreconditionFailed)]
    [Property("CaseId", "FA-01-JOB-02")]
    public async Task HandleAsync_ShouldPlanAgainAfterLosingToAnotherWriter(string conflictCode)
    {
        var planning = new RecordingUseCase<PlanFileAnalysesCommand, PlanFileAnalysesResultDto>(
            Failed(conflictCode), Nothing);

        var result = await new PlanFileAnalysesJobHandler(planning).HandleAsync(Context, FileCreated());

        Assert.That(result.Value, Is.EqualTo(new JobOutcome.Succeeded()));
        Assert.That(planning.Calls, Has.Count.EqualTo(2));
        Assert.That(planning.Calls[1], Is.EqualTo(planning.Calls[0]));
    }

    [TestCase(ErrorCodes.FileAnalysis.InvalidState, 2)]
    [TestCase(ErrorCodes.Common.PreconditionFailed, 2)]
    [TestCase(ErrorCodes.Common.DependencyUnavailable, 1)]
    [Property("CaseId", "FA-01-JOB-03")]
    public async Task HandleAsync_ShouldReturnTheLastPlanningError(string code, int calls)
    {
        var failures = Enumerable.Range(0, calls).Select(_ => Failed(code)).ToArray();
        var planning = new RecordingUseCase<PlanFileAnalysesCommand, PlanFileAnalysesResultDto>(failures);

        var result = await new PlanFileAnalysesJobHandler(planning).HandleAsync(Context, FileCreated());

        WorkerJobAssertions.AssertFailure(result, failures[^1].Errors[0]);
        Assert.That(planning.Calls, Has.Count.EqualTo(calls));
    }

    private static readonly JobContext Context = new(JobId, 1, FileAnalysisGroup, "file-analysis-w1", EventId);

    private static Result<PlanFileAnalysesResultDto> Failed(string code) =>
        Result.Fail<PlanFileAnalysesResultDto>(new ContentError(code, "planning failed"));
}
