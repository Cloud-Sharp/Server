using FluentValidation;
using CloudSharp.Core.Common.Errors;

namespace CloudSharp.Core.UseCases.Shares.Expirations;

public sealed record ExpireShareLinksCommand(
    int BatchSize);

internal sealed class ExpireShareLinksCommandValidator : AbstractValidator<ExpireShareLinksCommand>
{
    public ExpireShareLinksCommandValidator()
    {
        RuleFor(input => input.BatchSize)
            .GreaterThan(0)
            .WithErrorCode(ErrorCodes.ShareLink.BatchSizeInvalid)
            .WithMessage("Batch size must be positive.");
    }
}
