using System.Text.Json;
using CloudSharp.Core.Common.Errors;
using FluentValidation;

namespace CloudSharp.Core.Domain.Workers;

internal static class JobValidation
{
    internal static bool IsPublicId(Guid id) => id.Version == 7 && id.Variant is >= 8 and <= 11;

    internal static bool IsReference(string? value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 100;

    internal static bool IsTime(DateTimeOffset value) =>
        value.Offset == TimeSpan.Zero && value >= DateTimeOffset.UnixEpoch;

    internal static bool IsDuration(TimeSpan duration) =>
        duration > TimeSpan.Zero && duration <= DateTimeOffset.MaxValue - DateTimeOffset.UnixEpoch;

    internal static bool IsFailureCode(string? value) =>
        value is { Length: > 0 and <= 100 }
        && value.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c == '_')
        && value is not (ErrorCodes.Job.LeaseLost or ErrorCodes.Job.Duplicate or ErrorCodes.Common.DependencyUnavailable);

    internal static bool IsResultSummary(string? json)
    {
        if (json is null) return true;
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}

internal sealed class JobDeliveryValidator : AbstractValidator<JobDelivery>
{
    public JobDeliveryValidator()
    {
        RuleFor(x => x.Key.SourceEventId).Must(JobValidation.IsPublicId).WithErrorCode(ErrorCodes.Job.SchemaUnsupported);
        RuleFor(x => x.Key.ConsumerGroup).Must(JobValidation.IsReference).WithErrorCode(ErrorCodes.Job.SchemaUnsupported);
        RuleFor(x => x.SourceMessageId).Must(JobValidation.IsReference).WithErrorCode(ErrorCodes.Job.SchemaUnsupported);
        RuleFor(x => x.ConsumerName).Must(JobValidation.IsReference).WithErrorCode(ErrorCodes.Job.SchemaUnsupported);
        RuleFor(x => x.JobType).NotEmpty().WithErrorCode(ErrorCodes.Job.SchemaUnsupported)
            .MaximumLength(150).WithErrorCode(ErrorCodes.Job.SchemaUnsupported);
        RuleFor(x => x.JobVersion).GreaterThan(0).WithErrorCode(ErrorCodes.Job.SchemaUnsupported);
    }
}
