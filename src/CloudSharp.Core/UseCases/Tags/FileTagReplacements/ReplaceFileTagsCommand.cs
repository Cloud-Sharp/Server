using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.UseCases.Files;
using CloudSharp.Core.UseCases.Mounts;
using FluentValidation;

namespace CloudSharp.Core.UseCases.Tags.FileTagReplacements;

/// <summary>파일의 태그 집합을 교체한다. 빈 목록은 모든 태그를 제거하며 ExpectedVersion은 파일 버전이다.</summary>
public sealed record ReplaceFileTagsCommand(
    AuthorizedMountContext Mount,
    Guid FilePublicId,
    long ExpectedVersion,
    IReadOnlyList<Guid> TagPublicIds);

internal sealed class ReplaceFileTagsCommandValidator : AbstractValidator<ReplaceFileTagsCommand>
{
    private const int MaxFileTagCount = 20;

    public ReplaceFileTagsCommandValidator()
    {
        RuleFor(command => command.Mount).RequireAuthorizedMountContext();
        RuleFor(command => command.FilePublicId).RequireFilePublicId();

        RuleFor(command => command.ExpectedVersion)
            .GreaterThanOrEqualTo(1)
            .WithErrorCode(ErrorCodes.File.ExpectedVersionInvalid)
            .WithMessage("Expected version must be at least 1.");

        RuleFor(command => command.TagPublicIds)
            .Cascade(CascadeMode.Stop)
            .Must(ids => ids is { Count: <= MaxFileTagCount })
            .WithErrorCode(ErrorCodes.Tag.FileTagPublicIdsInvalid)
            .WithMessage($"A list of at most {MaxFileTagCount} tag public IDs is required.")
            .Must(ids => ids.Distinct().Count() == ids.Count)
            .WithErrorCode(ErrorCodes.Tag.FileTagPublicIdsInvalid)
            .WithMessage("Tag public IDs must be unique.");

        RuleForEach(command => command.TagPublicIds)
            .RequireTagPublicId()
            .When(command => command.TagPublicIds is { Count: <= MaxFileTagCount });
    }
}
