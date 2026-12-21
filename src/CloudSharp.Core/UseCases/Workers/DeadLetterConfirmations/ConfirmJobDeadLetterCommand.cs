using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Workers;
using FluentValidation;

namespace CloudSharp.Core.UseCases.Workers.DeadLetterConfirmations;

public sealed record ConfirmJobDeadLetterCommand(
    JobExecutionKey Key, Guid JobId, int Attempt, Guid FailureId, string DlqMessageId);

internal sealed class ConfirmJobDeadLetterCommandValidator : AbstractValidator<ConfirmJobDeadLetterCommand>
{
    public ConfirmJobDeadLetterCommandValidator()
    {
        RuleFor(x => x.Key.SourceEventId).Must(JobValidation.IsPublicId).WithErrorCode(ErrorCodes.Job.SchemaUnsupported);
        RuleFor(x => x.Key.ConsumerGroup).Must(JobValidation.IsReference).WithErrorCode(ErrorCodes.Job.SchemaUnsupported);
        RuleFor(x => x.JobId).Must(JobValidation.IsPublicId).WithErrorCode(ErrorCodes.Job.SchemaUnsupported);
        RuleFor(x => x.Attempt).GreaterThan(0).WithErrorCode(ErrorCodes.Job.SchemaUnsupported);
        RuleFor(x => x.FailureId).Must(JobValidation.IsPublicId).WithErrorCode(ErrorCodes.Job.SchemaUnsupported);
        RuleFor(x => x.DlqMessageId).Must(JobValidation.IsReference).WithErrorCode(ErrorCodes.Job.SchemaUnsupported);
    }
}
