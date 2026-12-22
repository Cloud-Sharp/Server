using System.Text.Json;
using System.Text.Json.Serialization;
using CloudSharp.Core.UseCases.Trash.Listings;
using CloudSharp.Infrastructure.Auth.Tokens;
using FluentResults;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Trash;

internal static class TrashPositionCursor
{
    public const int FolderGroup = 0;
    public const int FileGroup = 1;

    private const int CurrentVersion = 1;

    public static string IssueName(TrashListSort sort, int group, Guid publicId, string normalizedName)
    {
        if (sort is not (TrashListSort.Name or TrashListSort.Size) || !IsListingGroup(group))
        {
            throw new ArgumentOutOfRangeException(nameof(sort));
        }

        return Encode(sort, group, JsonSerializer.SerializeToElement(normalizedName), publicId);
    }

    public static string IssueSize(Guid publicId, long sizeBytes)
    {
        if (sizeBytes < 0) throw new ArgumentOutOfRangeException(nameof(sizeBytes));
        return Encode(TrashListSort.Size, FileGroup, JsonSerializer.SerializeToElement(sizeBytes), publicId);
    }

    public static string IssueTrashedAt(int group, Guid publicId, DateTimeOffset trashedAt)
    {
        if (!IsListingGroup(group)) throw new ArgumentOutOfRangeException(nameof(group));
        return Encode(
            TrashListSort.TrashedAt, group, JsonSerializer.SerializeToElement(trashedAt.UtcTicks), publicId);
    }

    public static bool TryRead(string cursor, TrashListSort sort, out Position position)
    {
        position = default;
        try
        {
            var bytes = Base64Url.Decode(cursor);
            if (!string.Equals(Base64Url.Encode(bytes), cursor, StringComparison.Ordinal)) return false;

            var payload = JsonSerializer.Deserialize<Payload>(bytes);
            if (payload is null
                || payload.Version != CurrentVersion
                || payload.PublicId == Guid.Empty
                || payload.Sort != SortLabel(sort)
                || payload.Group.ValueKind == JsonValueKind.Undefined
                || payload.Value.ValueKind == JsonValueKind.Undefined
                || !TryReadGroup(payload.Group, out var group)
                || !TryReadValue(payload.Value, sort, group, out position)
                || !bytes.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(payload)))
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
        DateTimeOffset? TrashedAt);

    private static string Encode(TrashListSort sort, int group, JsonElement value, Guid publicId) =>
        Base64Url.Encode(JsonSerializer.SerializeToUtf8Bytes(new Payload(
            CurrentVersion,
            SortLabel(sort),
            JsonSerializer.SerializeToElement(group == FolderGroup ? "FOLDER" : "FILE"),
            value,
            publicId)));

    private static bool TryReadGroup(JsonElement value, out int group)
    {
        group = value.ValueKind == JsonValueKind.String && value.GetString() is { } label
            ? label switch
            {
                "FOLDER" => FolderGroup,
                "FILE" => FileGroup,
                _ => -1,
            }
            : -1;
        return IsListingGroup(group);
    }

    private static bool TryReadValue(
        JsonElement value, TrashListSort sort, int group, out Position position)
    {
        position = default;
        if (sort == TrashListSort.Name || (sort == TrashListSort.Size && group == FolderGroup))
        {
            if (value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(value.GetString()))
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

        if (sort == TrashListSort.Size)
        {
            if (group != FileGroup) return false;
            position = position with { SizeBytes = number };
            return true;
        }

        if (sort != TrashListSort.TrashedAt || number > DateTime.MaxValue.Ticks) return false;
        position = position with { TrashedAt = new DateTimeOffset(number, TimeSpan.Zero) };
        return true;
    }

    private static bool IsListingGroup(int group) => group is FolderGroup or FileGroup;

    private static string SortLabel(TrashListSort sort) => sort switch
    {
        TrashListSort.Name => "NAME",
        TrashListSort.Size => "SIZE",
        TrashListSort.TrashedAt => "TRASHED_AT",
        _ => throw new ArgumentOutOfRangeException(nameof(sort), sort, null),
    };

    private sealed record Payload(
        [property: JsonPropertyName("version")] int Version,
        [property: JsonPropertyName("sort")] string? Sort,
        [property: JsonPropertyName("group")] JsonElement Group,
        [property: JsonPropertyName("value")] JsonElement Value,
        [property: JsonPropertyName("publicId")] Guid PublicId);
}
