using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Workers;
using CloudSharp.Core.Messaging;
using FluentValidation;

namespace CloudSharp.Core.UseCases.Workers.Executions;

/// <summary>식별할 수 없는 메시지도 보류·격리 여부를 결정할 수 있도록 원문에서 읽은 값과 해석한 본문을 나눈다.</summary>
public sealed record ExecuteWorkerJobCommand(
    string ConsumerGroup, string ConsumerName, string SourceMessageId,
    Guid? EventId, string? EventType, StreamEvent? Message);

internal sealed class ExecuteWorkerJobCommandValidator : AbstractValidator<ExecuteWorkerJobCommand>
{
    public ExecuteWorkerJobCommandValidator()
    {
        RuleFor(x => x.ConsumerGroup).Must(JobValidation.IsReference).WithErrorCode(ErrorCodes.Job.SchemaUnsupported);
        RuleFor(x => x.ConsumerName).Must(JobValidation.IsReference).WithErrorCode(ErrorCodes.Job.SchemaUnsupported);
        RuleFor(x => x.SourceMessageId).Must(JobValidation.IsReference).WithErrorCode(ErrorCodes.Job.SchemaUnsupported);
    }
}
