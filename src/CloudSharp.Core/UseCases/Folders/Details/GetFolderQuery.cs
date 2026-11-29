using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.UseCases.Mounts;
using FluentValidation;

namespace CloudSharp.Core.UseCases.Folders.Details;

/// <summary>FILES_READ 인가를 받은 Mount 안에서 폴더 상세와 현재 버전을 조회한다.</summary>
public sealed record GetFolderQuery(AuthorizedMountContext Mount, Guid FolderPublicId);

internal sealed class GetFolderQueryValidator : AbstractValidator<GetFolderQuery>
{
    public GetFolderQueryValidator()
    {
        RuleFor(query => query.Mount).RequireAuthorizedMountContext();
        RuleFor(query => query.FolderPublicId).RequireFolderPublicId();
    }
}
