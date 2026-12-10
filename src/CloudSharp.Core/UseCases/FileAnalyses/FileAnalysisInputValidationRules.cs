using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.UseCases.Mounts;
using FluentValidation;

namespace CloudSharp.Core.UseCases.FileAnalyses;

internal static class FileAnalysisInputValidationRules
{
    public static IRuleBuilderOptions<TInput, Guid> RequireAnalysisPublicId<TInput>(
        this IRuleBuilder<TInput, Guid> ruleBuilder) =>
        ruleBuilder
            .Must(MountInputValidationRules.IsPublicId)
            .WithErrorCode(ErrorCodes.Content.InvalidReference)
            .WithMessage("Analysis public ID must be an RFC-variant UUIDv7.");

    public static IRuleBuilderOptions<TInput, FileAnalysisType?> ValidateAnalysisType<TInput>(
        this IRuleBuilder<TInput, FileAnalysisType?> ruleBuilder) =>
        ruleBuilder
            .IsInEnum()
            .WithErrorCode(ErrorCodes.Content.ListTypeInvalid)
            .WithMessage("Analysis type must be MALWARE_SCAN, METADATA or THUMBNAIL.");
}
