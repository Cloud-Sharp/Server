using System.Text.Json;
using System.Text.Json.Serialization;
using CloudSharp.Infrastructure.Auth.Tokens;
using FluentResults;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Contents;

internal enum ContentReadSort
{
    Name = 1,
    Size,
    UpdatedAt,
    Relevance,
}

internal static class ContentPositionCursor
{
    public const int FolderGroup = 0;
    public const int FileGroup = 1;

    private const int CurrentVersion = 1;
    private static readonly JsonSerializerOptions JsonOptions = new();

    public static string IssueName(ContentReadSort sort, int group, Guid publicId, string normalizedName)
    {
        if (sort is not (ContentReadSort.Name or ContentReadSort.Size) || !IsListingGroup(group))
        {
            throw new ArgumentOutOfRangeException(nameof(sort));
        }

        return Encode(sort, group, JsonSerializer.SerializeToElement(normalizedName), publicId);
    }

    public static string IssueSize(Guid publicId, long sizeBytes)
    {
        if (sizeBytes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sizeBytes));
        }

        return Encode(ContentReadSort.Size, FileGroup, JsonSerializer.SerializeToElement(sizeBytes), publicId);
    }

    public static string IssueTimestamp(
        ContentReadSort sort,
        int group,
        Guid publicId,
        DateTimeOffset updatedAt)
    {
        if ((sort == ContentReadSort.UpdatedAt && !IsListingGroup(group))
            || (sort == ContentReadSort.Relevance && group is < 1 or > 3)
            || sort is not (ContentReadSort.UpdatedAt or ContentReadSort.Relevance))
        {
            throw new ArgumentOutOfRangeException(nameof(sort));
        }

        return Encode(sort, group, JsonSerializer.SerializeToElement(updatedAt.UtcTicks), publicId);
    }

    public static bool TryRead(string cursor, ContentReadSort sort, out Position position)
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
                || payload.Sort != SortLabel(sort)
                || payload.Group.ValueKind == JsonValueKind.Undefined
                || payload.Value.ValueKind == JsonValueKind.Undefined
                || !TryReadGroup(payload.Group, sort, out var group)
                || !TryReadValue(payload.Value, sort, group, out position)
                || !bytes.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions)))
            {
                return false;
            }

            position = position with { Group = group, PublicId = payload.PublicId };
            return true;
        }
        catch (Exception exception) when (exception is FormatException or JsonException)
        {
            return false;
        }
    }

    public static Error Invalid() => KeysetCursor.Invalid();

    public readonly record struct Position(
        int Group,
        Guid PublicId,
        string? NormalizedName,
        long? SizeBytes,
        DateTimeOffset? UpdatedAt);

    private static string Encode(ContentReadSort sort, int group, JsonElement value, Guid publicId)
    {
        var groupValue = sort == ContentReadSort.Relevance
            ? JsonSerializer.SerializeToElement(group)
            : JsonSerializer.SerializeToElement(group == FolderGroup ? "FOLDER" : "FILE");
        return Base64Url.Encode(JsonSerializer.SerializeToUtf8Bytes(
            new Payload(CurrentVersion, SortLabel(sort), groupValue, value, publicId),
            JsonOptions));
    }

    private static bool TryReadGroup(JsonElement value, ContentReadSort sort, out int group)
    {
        group = default;
        if (sort == ContentReadSort.Relevance)
        {
            return value.ValueKind == JsonValueKind.Number
                && value.TryGetInt32(out group)
                && group is >= 1 and <= 3;
        }

        group = value.ValueKind == JsonValueKind.String && value.GetString() is { } label
            ? label switch
            {
                "FOLDER" => FolderGroup,
                "FILE" => FileGroup,
                _ => -1,
            }
            : -1;
        return group >= 0;
    }

    private static bool TryReadValue(
        JsonElement value,
        ContentReadSort sort,
        int group,
        out Position position)
    {
        position = default;
        if (sort == ContentReadSort.Name || (sort == ContentReadSort.Size && group == FolderGroup))
        {
            if (value.ValueKind != JsonValueKind.String
                || string.IsNullOrWhiteSpace(value.GetString()))
            {
                return false;
            }

            position = position with { NormalizedName = value.GetString() };
            return true;
        }

        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out var number) || number < 0)
        {
            return false;
        }

        if (sort == ContentReadSort.Size)
        {
            if (group != FileGroup)
            {
                return false;
            }

            position = position with { SizeBytes = number };
            return true;
        }

        if (number > DateTime.MaxValue.Ticks)
        {
            return false;
        }

        position = position with { UpdatedAt = new DateTimeOffset(number, TimeSpan.Zero) };
        return true;
    }

    private static bool IsListingGroup(int group) => group is FolderGroup or FileGroup;

    private static string SortLabel(ContentReadSort sort) => sort switch
    {
        ContentReadSort.Name => "NAME",
        ContentReadSort.Size => "SIZE",
        ContentReadSort.UpdatedAt => "UPDATED_AT",
        ContentReadSort.Relevance => "RELEVANCE",
        _ => throw new ArgumentOutOfRangeException(nameof(sort), sort, null),
    };

    private sealed record Payload(
        [property: JsonPropertyName("version")] int Version,
        [property: JsonPropertyName("sort")] string? Sort,
        [property: JsonPropertyName("group")] JsonElement Group,
        [property: JsonPropertyName("value")] JsonElement Value,
        [property: JsonPropertyName("publicId")] Guid PublicId);
}
