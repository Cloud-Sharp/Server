using System.Collections.Frozen;
using System.Reflection;
using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.Workers;
using CloudSharp.Core.Messaging;
using CloudSharp.Core.UseCases.Workers.Dtos;
using FluentResults;

namespace CloudSharp.Core.UseCases.Workers;

public abstract record JobFailureClassification
{
    public sealed record Succeeded(JobOutcome.Succeeded Outcome) : JobFailureClassification;
    public sealed record Failed(string ErrorCode) : JobFailureClassification;
    public sealed record Hold(JobHoldReason Reason) : JobFailureClassification;
}

public static class JobFailurePolicy
{
    private static readonly FrozenSet<string> RegisteredCodes = typeof(ErrorCodes).GetNestedTypes()
        .SelectMany(type => type.GetFields(BindingFlags.Public | BindingFlags.Static))
        .Where(field => field.IsLiteral && field.FieldType == typeof(string))
        .Select(field => (string)field.GetRawConstantValue()!)
        .ToFrozenSet(StringComparer.Ordinal);

    public static string? CheckContract(
        IJobHandler? handler, Guid eventId, string eventType, StreamEvent? message)
    {
        if (handler is null)
        {
            return ErrorCodes.Job.HandlerNotFound;
        }

        if (message is null || message.EventId != eventId || message.EventType != eventType
            || !handler.SupportedVersions.Contains(message.EventVersion)
            || !EventCatalog.Routes.TryGetValue(eventType, out var route)
            || !EventCatalog.IsValid(message, route))
        {
            return ErrorCodes.Job.SchemaUnsupported;
        }

        return null;
    }

    public static JobFailureClassification Classify(Result<JobOutcome> result, JobMode mode)
    {
        if (result.IsFailed)
        {
            if (result.Errors.Any(IsDependencyUnavailable))
            {
                return new JobFailureClassification.Hold(JobHoldReason.DependencyUnavailable);
            }

            return new JobFailureClassification.Failed(
                SelectCode(result.Errors.Select(error => ErrorCode(error))));
        }

        return result.Value switch
        {
            null => ProcessingFailed(),
            JobOutcome.Succeeded success when !JobValidation.IsResultSummary(success.ResultJson) => ProcessingFailed(),
            JobOutcome.Succeeded success => new JobFailureClassification.Succeeded(success),
            JobOutcome.Failed failure when failure.ErrorCode == ErrorCodes.Common.DependencyUnavailable =>
                new JobFailureClassification.Hold(JobHoldReason.DependencyUnavailable),
            JobOutcome.Failed failure => new JobFailureClassification.Failed(SelectCode([failure.ErrorCode])),
            JobOutcome.Deferred when mode == JobMode.Leased =>
                new JobFailureClassification.Hold(JobHoldReason.Deferred),
            JobOutcome.Deferred => ProcessingFailed(),
            _ => ProcessingFailed(),
        };
    }

    public static JobFailureClassification Classify(Exception exception, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception switch
        {
            TimeoutException => new JobFailureClassification.Hold(JobHoldReason.Timeout),
            OperationCanceledException { InnerException: TimeoutException } =>
                new JobFailureClassification.Hold(JobHoldReason.Timeout),
            OperationCanceledException when cancellationToken.IsCancellationRequested =>
                new JobFailureClassification.Hold(JobHoldReason.Stopping),
            _ => ProcessingFailed(),
        };
    }

    private static string SelectCode(IEnumerable<string?> candidates) =>
        candidates.FirstOrDefault(code => JobValidation.IsFailureCode(code)
            && code is not null
            && code != ErrorCodes.Job.HandlerNotFound
            && RegisteredCodes.Contains(code)) ?? ErrorCodes.Job.ProcessingFailed;

    private static string? ErrorCode(IError error) =>
        error.Metadata.TryGetValue(CloudSharpError.ErrorCodeMetadataKey, out var value) ? value as string : null;

    private static bool IsDependencyUnavailable(IError error) =>
        ErrorCode(error) == ErrorCodes.Common.DependencyUnavailable;

    private static JobFailureClassification.Failed ProcessingFailed() => new(ErrorCodes.Job.ProcessingFailed);
}
