using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.UseCases.Contents;
using CloudSharp.Core.UseCases.Mounts;
using FluentValidation;

namespace CloudSharp.Core.UseCases.Files.AdminListings;

/// <summary>Space 구분 없이 검사 상태와 격리 해제 여부로 파일을 조회한다.</summary>
public sealed record ListAdminFilesQuery(
    AuthorizedAdminContext Admin,
    FileScanStatus ScanStatus = FileScanStatus.Malicious,
    bool? Released = null,
    string? Cursor = null,
    int Limit = 50);

internal sealed class ListAdminFilesQueryValidator : AbstractValidator<ListAdminFilesQuery>
{
    public ListAdminFilesQueryValidator()
    {
        RuleFor(query => query.Admin).RequireAuthorizedAdminContext();
        RuleFor(query => query.ScanStatus)
            .IsInEnum()
            .WithErrorCode(ErrorCodes.File.ScanStatusInvalid)
            .WithMessage("Scan status must be PENDING, PASSED, FAILED, MALICIOUS or SKIPPED.");
        RuleFor(query => query.Cursor).ValidateCursor();
        RuleFor(query => query.Limit).RequireContentPageLimit();
    }
}
