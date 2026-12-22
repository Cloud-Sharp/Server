using System.Text.Json;
using CloudSharp.Core.UseCases.Workers.Dtos;
using StackExchange.Redis;

namespace CloudSharp.Infrastructure.Messaging.DeadLetter;

internal static class DeadLetterWriter
{
    internal const string Stream = "cloudsharp:events:dlq";

    internal static async Task<string> WriteAsync(
        IDatabase db, JobFailureDto failure, JsonElement original, CancellationToken ct)
    {
        var body = JsonSerializer.Serialize(new
        {
            failure.FailureId,
            failure.Key.ConsumerGroup,
            failure.JobId,
            SourceStreamId = failure.SourceMessageId,
            failure.FailedAt,
            failure.ErrorCode,
            Event = original,
        }, JsonSerializerOptions.Web);
        ct.ThrowIfCancellationRequested();
        var id = await db.StreamAddAsync(Stream, "failure", body).WaitAsync(ct);
        return id.ToString();
    }
}
