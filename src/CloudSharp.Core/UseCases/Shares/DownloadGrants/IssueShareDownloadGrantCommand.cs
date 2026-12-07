using FluentValidation;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Downloads;
using CloudSharp.Core.UseCases.Files;

namespace CloudSharp.Core.UseCases.Shares.DownloadGrants;

/// <summary>토큰 형식 판정은 공개 접근 처리에서 미등록 링크와 동일한 404로 처리한다.</summary>
public sealed record IssueShareDownloadGrantCommand(
    string ShareToken,
    string? Password,
    Guid FilePublicId,
    DownloadGrantPurpose Purpose = DownloadGrantPurpose.Download)
{
    public override string ToString() => "IssueShareDownloadGrantCommand { ShareToken = [redacted], Password = [redacted] }";
}

internal sealed class IssueShareDownloadGrantCommandValidator : AbstractValidator<IssueShareDownloadGrantCommand>
{
    public IssueShareDownloadGrantCommandValidator()
    {
        RuleFor(input => input.Password).ValidateSharePassword();
        RuleFor(input => input.FilePublicId).RequireFilePublicId();
        RuleFor(input => input.Purpose)
            .IsInEnum()
            .WithErrorCode(ErrorCodes.ShareLink.PurposeInvalid)
            .WithMessage("Purpose must be DOWNLOAD or PREVIEW.");
    }
}
