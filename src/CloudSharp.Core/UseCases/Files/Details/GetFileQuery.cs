using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.UseCases.Mounts;
using FluentValidation;

namespace CloudSharp.Core.UseCases.Files.Details;

/// <summary>FILES_READ 인가를 받은 Mount 안에서 파일 상세와 현재 버전을 조회한다.</summary>
public sealed record GetFileQuery(AuthorizedMountContext Mount, Guid FilePublicId);

internal sealed class GetFileQueryValidator : AbstractValidator<GetFileQuery>
{
    public GetFileQueryValidator()
    {
        RuleFor(query => query.Mount).RequireAuthorizedMountContext();
        RuleFor(query => query.FilePublicId).RequireFilePublicId();
    }
}
