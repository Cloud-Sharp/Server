using System.Text.Json;
using CloudSharp.Core.Domain.Workers;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Workers;

/// <summary>저장 행과 도메인 실행 이력을 모든 열·마이크로초 시각·JSON 의미로 비교한다.</summary>
internal static class JobExecutionTestAssertions
{
    public static DateTimeOffset ToMicrosecond(DateTimeOffset value)
    {
        var utc = value.ToUniversalTime();
        var ticks = utc.Ticks - utc.Ticks % 10;
        return new DateTimeOffset(ticks, TimeSpan.Zero);
    }

    public static bool SameInstant(DateTimeOffset? expected, DateTimeOffset? actual)
    {
        if (expected is null || actual is null)
        {
            return expected is null && actual is null;
        }

        return ToMicrosecond(expected.Value) == ToMicrosecond(actual.Value);
    }

    public static void AssertRowsEqual(JobExecutionRow expected, JobExecutionRow actual)
    {
        Assert.Multiple(() =>
        {
            Assert.That(actual.Id, Is.EqualTo(expected.Id), nameof(JobExecutionRow.Id));
            Assert.That(actual.JobId, Is.EqualTo(expected.JobId), nameof(JobExecutionRow.JobId));
            Assert.That(actual.SourceEventId, Is.EqualTo(expected.SourceEventId), nameof(JobExecutionRow.SourceEventId));
            Assert.That(actual.ConsumerGroup, Is.EqualTo(expected.ConsumerGroup), nameof(JobExecutionRow.ConsumerGroup));
            Assert.That(actual.SourceStreamId, Is.EqualTo(expected.SourceStreamId), nameof(JobExecutionRow.SourceStreamId));
            Assert.That(actual.JobType, Is.EqualTo(expected.JobType), nameof(JobExecutionRow.JobType));
            Assert.That(actual.JobVersion, Is.EqualTo(expected.JobVersion), nameof(JobExecutionRow.JobVersion));
            Assert.That(actual.Status, Is.EqualTo(expected.Status), nameof(JobExecutionRow.Status));
            Assert.That(actual.ConsumerName, Is.EqualTo(expected.ConsumerName), nameof(JobExecutionRow.ConsumerName));
            Assert.That(actual.Attempt, Is.EqualTo(expected.Attempt), nameof(JobExecutionRow.Attempt));
            Assert.That(actual.FailureId, Is.EqualTo(expected.FailureId), nameof(JobExecutionRow.FailureId));
            Assert.That(actual.DlqMessageId, Is.EqualTo(expected.DlqMessageId), nameof(JobExecutionRow.DlqMessageId));
            AssertJsonEqual(expected.ResultJson, actual.ResultJson, nameof(JobExecutionRow.ResultJson));
            Assert.That(actual.LastErrorCode, Is.EqualTo(expected.LastErrorCode), nameof(JobExecutionRow.LastErrorCode));
            AssertTimestampEqual(expected.StartedAt, actual.StartedAt, nameof(JobExecutionRow.StartedAt));
            AssertTimestampEqual(expected.HeartbeatAt, actual.HeartbeatAt, nameof(JobExecutionRow.HeartbeatAt));
            AssertTimestampEqual(expected.LeaseExpiresAt, actual.LeaseExpiresAt, nameof(JobExecutionRow.LeaseExpiresAt));
            AssertTimestampEqual(expected.CompletedAt, actual.CompletedAt, nameof(JobExecutionRow.CompletedAt));
        });
    }

    /// <summary>저장 행의 모든 열이 도메인 실행 이력과 일치하는지 확인한다.</summary>
    public static void AssertMatchesRow(WorkerJobExecution execution, JobExecutionRow row)
    {
        var key = new JobExecutionKey(row.SourceEventId, row.ConsumerGroup);
        var delivery = new JobDelivery(key, row.SourceStreamId, row.ConsumerName, row.JobType, row.JobVersion);
        Assert.Multiple(() =>
        {
            Assert.That(execution.Id, Is.EqualTo(row.Id), nameof(WorkerJobExecution.Id));
            Assert.That(execution.JobId, Is.EqualTo(row.JobId), nameof(WorkerJobExecution.JobId));
            Assert.That(execution.Key, Is.EqualTo(key), nameof(WorkerJobExecution.Key));
            Assert.That(execution.Delivery, Is.EqualTo(delivery), nameof(WorkerJobExecution.Delivery));
            Assert.That(JobExecutionStatusLabels.FromDomain(execution.Status), Is.EqualTo(row.Status),
                nameof(WorkerJobExecution.Status));
            Assert.That(execution.Attempt, Is.EqualTo(row.Attempt), nameof(WorkerJobExecution.Attempt));
            AssertTimestampEqual(row.StartedAt, execution.StartedAt, nameof(WorkerJobExecution.StartedAt));
            AssertTimestampEqual(row.HeartbeatAt, execution.HeartbeatAt, nameof(WorkerJobExecution.HeartbeatAt));
            AssertTimestampEqual(row.LeaseExpiresAt, execution.LeaseExpiresAt, nameof(WorkerJobExecution.LeaseExpiresAt));
            AssertTimestampEqual(row.CompletedAt, execution.CompletedAt, nameof(WorkerJobExecution.CompletedAt));
            Assert.That(execution.FailureId, Is.EqualTo(row.FailureId), nameof(WorkerJobExecution.FailureId));
            Assert.That(execution.LastErrorCode, Is.EqualTo(row.LastErrorCode), nameof(WorkerJobExecution.LastErrorCode));
            Assert.That(execution.DlqMessageId, Is.EqualTo(row.DlqMessageId), nameof(WorkerJobExecution.DlqMessageId));
            AssertJsonEqual(row.ResultJson, execution.ResultJson, nameof(WorkerJobExecution.ResultJson));
            if (row.Status == JobExecutionStatusLabels.Processing)
            {
                var expectedLease = new JobLease(row.JobId, row.Attempt,
                    row.LeaseExpiresAt!.Value - row.HeartbeatAt);
                Assert.That(execution.Lease, Is.EqualTo(expectedLease), nameof(WorkerJobExecution.Lease));
            }
            else
            {
                Assert.That(execution.LeaseExpiresAt, Is.Null, nameof(WorkerJobExecution.LeaseExpiresAt));
                Assert.That(execution.Lease, Is.Null, nameof(WorkerJobExecution.Lease));
            }
        });
    }

    /// <summary>두 도메인 실행 이력이 같은 값인지 확인한다. 같은 인스턴스인지는 따로 확인한다.</summary>
    public static void AssertEquivalentExecution(
        WorkerJobExecution expected, WorkerJobExecution actual, bool compareId = true)
    {
        Assert.Multiple(() =>
        {
            if (compareId)
            {
                Assert.That(actual.Id, Is.EqualTo(expected.Id), nameof(WorkerJobExecution.Id));
            }

            Assert.That(actual.JobId, Is.EqualTo(expected.JobId), nameof(WorkerJobExecution.JobId));
            Assert.That(actual.Delivery, Is.EqualTo(expected.Delivery), nameof(WorkerJobExecution.Delivery));
            Assert.That(actual.Status, Is.EqualTo(expected.Status), nameof(WorkerJobExecution.Status));
            Assert.That(actual.Attempt, Is.EqualTo(expected.Attempt), nameof(WorkerJobExecution.Attempt));
            AssertTimestampEqual(expected.StartedAt, actual.StartedAt, nameof(WorkerJobExecution.StartedAt));
            AssertTimestampEqual(expected.HeartbeatAt, actual.HeartbeatAt, nameof(WorkerJobExecution.HeartbeatAt));
            AssertTimestampEqual(expected.LeaseExpiresAt, actual.LeaseExpiresAt, nameof(WorkerJobExecution.LeaseExpiresAt));
            AssertTimestampEqual(expected.CompletedAt, actual.CompletedAt, nameof(WorkerJobExecution.CompletedAt));
            Assert.That(actual.FailureId, Is.EqualTo(expected.FailureId), nameof(WorkerJobExecution.FailureId));
            Assert.That(actual.LastErrorCode, Is.EqualTo(expected.LastErrorCode), nameof(WorkerJobExecution.LastErrorCode));
            Assert.That(actual.DlqMessageId, Is.EqualTo(expected.DlqMessageId), nameof(WorkerJobExecution.DlqMessageId));
            AssertJsonEqual(expected.ResultJson, actual.ResultJson, nameof(WorkerJobExecution.ResultJson));
            Assert.That(actual.Lease, Is.EqualTo(expected.Lease), nameof(WorkerJobExecution.Lease));
        });
    }

    public static void AssertTimestampEqual(DateTimeOffset? expected, DateTimeOffset? actual, string name)
    {
        Assert.That(actual is null, Is.EqualTo(expected is null), $"{name}: expected {expected}, actual {actual}");
        if (expected is null || actual is null)
        {
            return;
        }

        Assert.That(actual.Value.Offset, Is.EqualTo(TimeSpan.Zero), $"{name}: offset");
        Assert.That(ToMicrosecond(actual.Value), Is.EqualTo(ToMicrosecond(expected.Value)), name);
    }

    public static void AssertTimestampInRange(
        DateTimeOffset actual, DateTimeOffset before, DateTimeOffset after, string name)
    {
        Assert.Multiple(() =>
        {
            Assert.That(actual.Offset, Is.EqualTo(TimeSpan.Zero), $"{name}: offset");
            Assert.That(actual, Is.GreaterThanOrEqualTo(before), $"{name}: before range");
            Assert.That(actual, Is.LessThanOrEqualTo(after), $"{name}: after range");
        });
    }

    public static void AssertJsonEqual(string? expected, string? actual, string name)
    {
        if (expected is null || actual is null)
        {
            Assert.That(actual, Is.EqualTo(expected), $"{name}: expected {expected ?? "null"}, actual {actual ?? "null"}");
            return;
        }

        using var left = JsonDocument.Parse(expected);
        using var right = JsonDocument.Parse(actual);
        Assert.That(JsonEquals(left.RootElement, right.RootElement), Is.True,
            $"{name}: expected {expected}, actual {actual}");
    }

    private static bool JsonEquals(JsonElement left, JsonElement right)
    {
        if (left.ValueKind != right.ValueKind)
        {
            return false;
        }

        switch (left.ValueKind)
        {
            case JsonValueKind.Object:
                var leftProperties = left.EnumerateObject().ToDictionary(property => property.Name, property => property.Value);
                var rightProperties = right.EnumerateObject().ToDictionary(property => property.Name, property => property.Value);
                return leftProperties.Count == rightProperties.Count
                    && leftProperties.All(pair => rightProperties.TryGetValue(pair.Key, out var other)
                        && JsonEquals(pair.Value, other));
            case JsonValueKind.Array:
                var leftItems = left.EnumerateArray().ToArray();
                var rightItems = right.EnumerateArray().ToArray();
                return leftItems.Length == rightItems.Length
                    && leftItems.Zip(rightItems).All(pair => JsonEquals(pair.First, pair.Second));
            case JsonValueKind.Number:
                return left.TryGetDecimal(out var leftNumber) && right.TryGetDecimal(out var rightNumber)
                    ? leftNumber == rightNumber
                    : left.GetRawText() == right.GetRawText();
            case JsonValueKind.String:
                return left.GetString() == right.GetString();
            default:
                return true;
        }
    }
}
