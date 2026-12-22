using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Messaging;
using CloudSharp.Core.UseCases.Workers;
using CloudSharp.Infrastructure.Messaging;
using FluentResults;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Messaging;

[TestFixture]
public sealed class AvailabilityAwareJobHandlerTests
{
    [TestCase(PostgresErrorCodes.AdminShutdown)]
    [TestCase(PostgresErrorCodes.DeadlockDetected)]
    [TestCase(PostgresErrorCodes.SerializationFailure)]
    public async Task HandleAsync_ShouldHoldTheJobAfterATransientDatabaseFailure(string sqlState)
    {
        var result = await HandleAsync(sqlState);

        Assert.That(JobFailurePolicy.Classify(result, JobMode.Leased),
            Is.EqualTo(new JobFailureClassification.Hold(Core.UseCases.Workers.Dtos.JobHoldReason.DependencyUnavailable)));
    }

    [TestCase(PostgresErrorCodes.SyntaxError)]
    [TestCase(PostgresErrorCodes.UniqueViolation)]
    public void HandleAsync_ShouldPropagateFailuresThatRepeatingCannotResolve(string sqlState)
    {
        Assert.ThrowsAsync<InvalidOperationException>(() => HandleAsync(sqlState));
    }

    // SaveChanges 중의 오류는 EF와 Npgsql 실행 전략이 차례로 감싼 채 처리기 밖으로 나온다.
    private static Task<Result<JobOutcome>> HandleAsync(string sqlState) =>
        new AvailabilityAwareJobHandler(new FailingHandler(new InvalidOperationException("transient",
                new DbUpdateException("save", new PostgresException("failed", "ERROR", "ERROR", sqlState)))))
            .HandleAsync(new JobContext(Guid.CreateVersion7(), 1, Consumers.Metadata, "metadata-w1", Guid.CreateVersion7()), null!);

    private sealed class FailingHandler(Exception error) : IJobHandler
    {
        public string ConsumerGroup => Consumers.Metadata;
        public string EventType => "FileAnalysisPlanned";
        public IReadOnlySet<int> SupportedVersions { get; } = new HashSet<int> { 1 };
        public JobMode Mode => JobMode.Leased;
        public int ContractVersion => 1;

        public Task<Result<JobOutcome>> HandleAsync(
            JobContext context, StreamEvent message, CancellationToken cancellationToken = default) =>
            Task.FromException<Result<JobOutcome>>(error);
    }
}
