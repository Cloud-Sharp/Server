using FluentValidation;

namespace CloudSharp.Core.UseCases.Shares.Verifications;

/// <summary>토큰 형식 판정은 공개 접근 처리에서 미등록 링크와 동일한 404로 처리한다.</summary>
public sealed record VerifyShareLinkQuery(
    string ShareToken,
    string? Password = null)
{
    public override string ToString() => "VerifyShareLinkQuery { ShareToken = [redacted], Password = [redacted] }";
}

internal sealed class VerifyShareLinkQueryValidator : AbstractValidator<VerifyShareLinkQuery>
{
    public VerifyShareLinkQueryValidator()
    {
        RuleFor(input => input.Password).ValidateSharePassword();
    }
}
