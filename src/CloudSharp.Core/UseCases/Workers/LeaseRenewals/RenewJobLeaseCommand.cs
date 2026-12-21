using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Workers;
using FluentValidation;

namespace CloudSharp.Core.UseCases.Workers.LeaseRenewals;

public sealed record RenewJobLeaseCommand(JobLease Lease);

internal sealed class RenewJobLeaseCommandValidator : AbstractValidator<RenewJobLeaseCommand>
{
    public RenewJobLeaseCommandValidator()
    {
        RuleFor(x => x.Lease.JobId).Must(JobValidation.IsPublicId).WithErrorCode(ErrorCodes.Job.SchemaUnsupported);
        RuleFor(x => x.Lease.Attempt).GreaterThan(0).WithErrorCode(ErrorCodes.Job.SchemaUnsupported);
        RuleFor(x => x.Lease.Duration).Must(JobValidation.IsDuration).WithErrorCode(ErrorCodes.Job.SchemaUnsupported);
    }
}
