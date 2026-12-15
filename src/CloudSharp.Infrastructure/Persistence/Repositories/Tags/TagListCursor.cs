using System.Text.Json;
using System.Text.Json.Serialization;
using CloudSharp.Core.UseCases.Tags.Listings;
using CloudSharp.Infrastructure.Auth.Tokens;
using FluentResults;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Tags;

internal static class TagListCursor
{
    private const int CurrentVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string Issue(Guid publicId, string normalizedName) =>
        Encode(new Payload(CurrentVersion, publicId, normalizedName, null));

    public static string Issue(Guid publicId, DateTimeOffset createdAt) =>
        Encode(new Payload(CurrentVersion, publicId, null, createdAt.UtcTicks));

    public static bool TryRead(string cursor, TagListSort sort, out Position position)
    {
        position = default;
        try
        {
            var bytes = Base64Url.Decode(cursor);
            if (!string.Equals(Base64Url.Encode(bytes), cursor, StringComparison.Ordinal))
            {
                return false;
            }

            var payload = JsonSerializer.Deserialize<Payload>(bytes, JsonOptions);
            if (payload is null
                || payload.Version != CurrentVersion
                || payload.PublicId == Guid.Empty
                || payload.CreatedAtTicks is < 0
                || payload.CreatedAtTicks > DateTime.MaxValue.Ticks)
            {
                return false;
            }

            var hasName = payload.NormalizedName is not null;
            var hasCreatedAt = payload.CreatedAtTicks.HasValue;
            if (hasName == hasCreatedAt
                || (hasName && string.IsNullOrWhiteSpace(payload.NormalizedName))
                || (sort == TagListSort.Name) != hasName
                || !bytes.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions)))
            {
                return false;
            }

            position = new Position(
                payload.PublicId,
                payload.NormalizedName,
                payload.CreatedAtTicks is { } ticks ? new DateTimeOffset(ticks, TimeSpan.Zero) : null);
            return true;
        }
        catch (Exception exception) when (exception is FormatException or JsonException)
        {
            return false;
        }
    }

    public static Error Invalid() => KeysetCursor.Invalid();

    public readonly record struct Position(
        Guid PublicId,
        string? NormalizedName,
        DateTimeOffset? CreatedAt);

    private static string Encode(Payload payload) =>
        Base64Url.Encode(JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions));

    private sealed record Payload(
        [property: JsonPropertyName("v")] int Version,
        [property: JsonPropertyName("id")] Guid PublicId,
        [property: JsonPropertyName("n")] string? NormalizedName,
        [property: JsonPropertyName("t")] long? CreatedAtTicks);
}
