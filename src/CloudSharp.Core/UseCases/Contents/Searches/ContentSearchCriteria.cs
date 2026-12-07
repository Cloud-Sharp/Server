using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.UseCases.Mounts;
using FluentValidation;

namespace CloudSharp.Core.UseCases.Contents.Searches;

/// <summary>Mount와 Space 콘텐츠 검색에 공통으로 쓰는 조건이다. Sort와 Descending은 생략 여부를 보존한다.</summary>
public sealed record ContentSearchCriteria(
    string? Text,
    IReadOnlyList<Guid> TagPublicIds,
    ContentEntryTypeFilter Type = ContentEntryTypeFilter.All,
    ContentLifecycleStatus LifecycleStatus = ContentLifecycleStatus.Active,
    ContentSearchSort? Sort = null,
    bool? Descending = null)
{
    internal ContentSearchSort EffectiveSort =>
        Sort ?? (Text is null ? ContentSearchSort.UpdatedAt : ContentSearchSort.Relevance);

    internal ContentSearchReadCriteria ToReadCriteria()
    {
        var normalizedText = Text?.Trim().ToUpperInvariant();
        return new ContentSearchReadCriteria(
            normalizedText,
            normalizedText is null ? [] : SplitTerms(normalizedText),
            TagPublicIds.Distinct().ToArray(),
            Type,
            LifecycleStatus,
            EffectiveSort,
            Descending ?? true);
    }

    internal static string[] SplitTerms(string text) =>
        text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
}

public enum ContentSearchSort
{
    Relevance = 1,
    Name,
    Size,
    UpdatedAt,
}

internal sealed class ContentSearchCriteriaValidator : AbstractValidator<ContentSearchCriteria>
{
    private const int MaxTermCount = 10;
    private const int MaxTagCount = 10;

    public ContentSearchCriteriaValidator()
    {
        RuleFor(criteria => criteria.Text)
            .Cascade(CascadeMode.Stop)
            .Must(text => text is null || text.Trim().Length is >= 1 and <= 200)
            .WithErrorCode(ErrorCodes.Content.SearchTextLengthInvalid)
            .WithMessage("Search text must be between 1 and 200 characters after trimming.")
            .Must(text => text is null || ContentSearchCriteria.SplitTerms(text.Trim()).Length <= MaxTermCount)
            .WithErrorCode(ErrorCodes.Content.SearchTermCountInvalid)
            .WithMessage($"Search text must contain at most {MaxTermCount} terms.")
            .Must((criteria, text) => text is not null || criteria.Sort != ContentSearchSort.Relevance)
            .WithErrorCode(ErrorCodes.Content.SearchRelevanceTextRequired)
            .WithMessage("Search text is required for RELEVANCE sort.")
            .Must((criteria, text) => text is not null || criteria.TagPublicIds is { Count: > 0 })
            .WithErrorCode(ErrorCodes.Content.SearchConditionRequired)
            .WithMessage("Search text or at least one tag public ID is required.");

        RuleFor(criteria => criteria.TagPublicIds)
            .Cascade(CascadeMode.Stop)
            .NotNull()
            .WithErrorCode(ErrorCodes.Content.SearchTagPublicIdsRequired)
            .WithMessage("Tag public IDs must be provided as a list.")
            .Must(ids => ids.Distinct().Take(MaxTagCount + 1).Count() <= MaxTagCount)
            .WithErrorCode(ErrorCodes.Content.SearchTagCountInvalid)
            .WithMessage($"Search supports at most {MaxTagCount} distinct tag public IDs.");

        RuleForEach(criteria => criteria.TagPublicIds)
            .Must(MountInputValidationRules.IsPublicId)
            .WithErrorCode(ErrorCodes.Content.SearchTagPublicIdInvalid)
            .WithMessage("Tag public ID must be an RFC-variant UUIDv7.");

        RuleFor(criteria => criteria.Type).RequireContentEntryType();

        RuleFor(criteria => criteria.LifecycleStatus)
            .Must(status => status is ContentLifecycleStatus.Active or ContentLifecycleStatus.Trashing)
            .WithErrorCode(ErrorCodes.Content.SearchLifecycleStatusInvalid)
            .WithMessage("Lifecycle status must be ACTIVE or TRASHING.");

        RuleFor(criteria => criteria.Sort)
            .IsInEnum()
            .WithErrorCode(ErrorCodes.Content.ListSortInvalid)
            .WithMessage("Sort must be RELEVANCE, NAME, SIZE or UPDATED_AT.");

        RuleFor(criteria => criteria.Descending)
            .Null()
            .WithErrorCode(ErrorCodes.Content.SearchRelevanceDirectionInvalid)
            .WithMessage("Sort direction must be omitted for RELEVANCE sort.")
            .When(criteria => criteria.EffectiveSort == ContentSearchSort.Relevance);
    }
}
