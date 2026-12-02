using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Policies.Authorization;
using CloudSharp.Core.UseCases.Spaces;
using FluentValidation;

namespace CloudSharp.Core.UseCases.Tags.Merges;

/// <summary>원본 태그를 대상 태그로 병합한다. ExpectedVersion은 대상 태그의 버전이다.</summary>
public sealed record MergeTagsCommand(
    AuthorizedSpaceContext Space,
    Guid TargetTagPublicId,
    long ExpectedVersion,
    IReadOnlyList<Guid> SourceTagPublicIds);

internal sealed class MergeTagsCommandValidator : AbstractValidator<MergeTagsCommand>
{
    private const int MaxSourceTagCount = 20;

    public MergeTagsCommandValidator()
    {
        RuleFor(command => command.Space).RequireAuthorizedSpaceContext();
        RuleFor(command => command.TargetTagPublicId).RequireTagPublicId();
        RuleFor(command => command.ExpectedVersion).RequireTagExpectedVersion();

        RuleFor(command => command.SourceTagPublicIds)
            .Cascade(CascadeMode.Stop)
            .Must(ids => ids is { Count: >= 1 and <= MaxSourceTagCount })
            .WithErrorCode(ErrorCodes.Tag.SourceTagPublicIdsInvalid)
            .WithMessage($"Between 1 and {MaxSourceTagCount} source tag public IDs are required.")
            .Must(ids => ids.Distinct().Count() == ids.Count)
            .WithErrorCode(ErrorCodes.Tag.SourceTagPublicIdsInvalid)
            .WithMessage("Source tag public IDs must be unique.")
            .Must((command, ids) => !ids.Contains(command.TargetTagPublicId))
            .WithErrorCode(ErrorCodes.Tag.SourceTagPublicIdsInvalid)
            .WithMessage("Source tag public IDs cannot include the target tag public ID.");

        RuleForEach(command => command.SourceTagPublicIds)
            .RequireTagPublicId()
            .When(command => command.SourceTagPublicIds is { Count: <= MaxSourceTagCount });
    }
}
