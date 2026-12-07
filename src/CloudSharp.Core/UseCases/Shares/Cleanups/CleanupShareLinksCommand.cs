using FluentValidation;
using CloudSharp.Core.Common.Errors;

namespace CloudSharp.Core.UseCases.Shares.Cleanups;

public sealed record CleanupShareLinksCommand(
    int BatchSize);

internal sealed class CleanupShareLinksCommandValidator : AbstractValidator<CleanupShareLinksCommand>
{
    public CleanupShareLinksCommandValidator()
    {
        RuleFor(input => input.BatchSize)
            .GreaterThan(0)
            .WithErrorCode(ErrorCodes.ShareLink.BatchSizeInvalid)
            .WithMessage("Batch size must be positive.");
    }
}
