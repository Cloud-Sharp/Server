using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.UseCases.Workers.Dtos;
using FluentResults;
using NUnit.Framework;

namespace CloudSharp.Core.Tests.UseCases.Workers;

internal static class WorkerJobAssertions
{
    public static ExecuteWorkerJobResultDto.Ack AssertAck(
        Result<ExecuteWorkerJobResultDto> result, JobAckReason reason, JobNotice? notice = null)
    {
        Assert.That(result.IsSuccess, Is.True, FailureMessage(result.Errors));
        var ack = result.Value as ExecuteWorkerJobResultDto.Ack;
        Assert.That(ack, Is.Not.Null, "Expected Ack result.");
        Assert.That(ack!.Reason, Is.EqualTo(reason));
        Assert.That(ack.Notice, Is.EqualTo(notice));
        return ack;
    }

    public static ExecuteWorkerJobResultDto.Hold AssertHold(
        Result<ExecuteWorkerJobResultDto> result, JobHoldReason? reason = null)
    {
        Assert.That(result.IsSuccess, Is.True, FailureMessage(result.Errors));
        var hold = result.Value as ExecuteWorkerJobResultDto.Hold;
        Assert.That(hold, Is.Not.Null, "Expected Hold result.");
        if (reason is { } expected)
        {
            Assert.That(hold!.Reason, Is.EqualTo(expected));
        }

        return hold!;
    }

    public static JobFailureDto AssertDeadLetter(Result<ExecuteWorkerJobResultDto> result)
    {
        Assert.That(result.IsSuccess, Is.True, FailureMessage(result.Errors));
        var deadLetter = result.Value as ExecuteWorkerJobResultDto.WriteDeadLetter;
        Assert.That(deadLetter, Is.Not.Null, "Expected WriteDeadLetter result.");
        return deadLetter!.Failure;
    }

    public static void AssertFailure<T>(Result<T> result, IError error)
    {
        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors, Has.Count.EqualTo(1));
        Assert.That(result.Errors[0], Is.SameAs(error));
    }

    public static void AssertValidationFailure<T>(Result<T> result, params string[] fields)
    {
        Assert.That(result.IsFailed, Is.True);
        Assert.That(result.Errors.Select(error => error.Metadata["ErrorCode"]),
            Is.All.EqualTo(ErrorCodes.Job.SchemaUnsupported));
        Assert.That(result.Errors.Select(error => error.Metadata["PropertyName"]),
            Is.EquivalentTo(fields));
    }

    public static void AssertPublicId(Guid id)
    {
        Assert.That(id.Version, Is.EqualTo(7));
        Assert.That(id.Variant, Is.InRange(8, 11));
    }

    public static void AssertOrdered(IReadOnlyList<string> entries, params string[] expected)
    {
        var previous = -1;
        foreach (var entry in expected)
        {
            var index = IndexOf(entries, entry, previous + 1);
            Assert.That(index, Is.GreaterThanOrEqualTo(0),
                $"Missing ordered entry '{entry}' in: {string.Join(", ", entries)}");
            previous = index;
        }
    }

    private static int IndexOf(IReadOnlyList<string> entries, string entry, int start)
    {
        for (var i = start; i < entries.Count; i++)
        {
            if (entries[i] == entry)
            {
                return i;
            }
        }

        return -1;
    }

    private static string FailureMessage(IReadOnlyList<IError> errors) =>
        errors.Count == 0 ? string.Empty : string.Join("; ", errors.Select(error => error.Message));
}
