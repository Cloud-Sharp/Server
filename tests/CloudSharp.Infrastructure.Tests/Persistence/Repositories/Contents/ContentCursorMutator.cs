using System.Buffers.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Contents;

internal enum CursorField
{
    Version,
    SortKind,
    Group,
    SortValue,
    PublicId,
}

/// <summary>
/// Content 위치 토큰의 payload를 시험에서 변형한다. Content cursor codec이 아직 없으므로
/// base64url JSON을 잠정 표현으로 다루며, 실제 표현이 달라지면 키를 찾지 못해 분명하게 실패한다.
/// 프로덕션 직렬화 계약을 새로 정하지 않는다.
/// </summary>
internal static class ContentCursorMutator
{
    public static JsonObject Decode(string cursor)
    {
        try
        {
            var bytes = Base64Url.DecodeFromChars(cursor);
            return JsonNode.Parse(bytes)!.AsObject();
        }
        catch (Exception exception)
        {
            Assert.Fail($"Content cursor is not base64url JSON ({exception.Message}): {cursor}");
            throw;
        }
    }

    public static string Encode(JsonObject payload) =>
        Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(payload));

    public static string Remove(string cursor, CursorField field)
    {
        var payload = Decode(cursor);
        var key = RequireKey(payload, field);
        payload.Remove(key);
        return Encode(payload);
    }

    public static string SetSortKind(string cursor, string sortKind)
    {
        var payload = Decode(cursor);
        payload[RequireKey(payload, CursorField.SortKind)] = sortKind;
        return Encode(payload);
    }

    public static string SetVersion(string cursor, int version)
    {
        var payload = Decode(cursor);
        payload[RequireKey(payload, CursorField.Version)] = version;
        return Encode(payload);
    }

    public static string SetGroup(string cursor, JsonNode value)
    {
        var payload = Decode(cursor);
        payload[RequireKey(payload, CursorField.Group)] = value;
        return Encode(payload);
    }

    public static string SetSortValue(string cursor, JsonNode value)
    {
        var payload = Decode(cursor);
        payload[RequireKey(payload, CursorField.SortValue)] = value;
        return Encode(payload);
    }

    public static string SetSortValueAndGroup(string cursor, JsonNode value, JsonNode group)
    {
        var payload = Decode(cursor);
        payload[RequireKey(payload, CursorField.SortValue)] = value;
        payload[RequireKey(payload, CursorField.Group)] = group;
        return Encode(payload);
    }

    private static string RequireKey(JsonObject payload, CursorField field)
    {
        var key = ResolveKey(payload, field);
        Assert.That(
            key,
            Is.Not.Null,
            $"Content cursor payload has no {field} field: {payload.ToJsonString()}");
        return key!;
    }

    private static string? ResolveKey(JsonObject payload, CursorField field)
    {
        var keys = payload.Select(pair => pair.Key).ToArray();
        return field switch
        {
            CursorField.Version => keys.FirstOrDefault(key => key is "v" or "version")
                ?? keys.FirstOrDefault(key => IsInteger(payload[key])),
            CursorField.SortKind => keys.FirstOrDefault(key => key is "sort" or "sortKind" or "kind")
                ?? keys.FirstOrDefault(key => payload[key] is JsonValue value
                    && value.TryGetValue<string>(out var text)
                    && IsSortKind(text)),
            CursorField.Group => keys.FirstOrDefault(key => key is "group" or "stage" or "rank"),
            CursorField.PublicId => keys.FirstOrDefault(key => key is "id" or "publicId" or "pid")
                ?? keys.FirstOrDefault(key => payload[key] is JsonValue value
                    && value.TryGetValue<string>(out var text)
                    && Guid.TryParse(text, out _)),
            _ => ResolveSortValueKey(payload),
        };
    }

    private static string? ResolveSortValueKey(JsonObject payload)
    {
        var reserved = new[]
        {
            ResolveKeyCore(payload, CursorField.Version),
            ResolveKeyCore(payload, CursorField.SortKind),
            ResolveKeyCore(payload, CursorField.Group),
            ResolveKeyCore(payload, CursorField.PublicId),
        };
        return payload
            .Select(pair => pair.Key)
            .FirstOrDefault(key => !reserved.Contains(key));
    }

    private static string? ResolveKeyCore(JsonObject payload, CursorField field) => field switch
    {
        CursorField.Version => payload.Select(pair => pair.Key).FirstOrDefault(key => key is "v" or "version")
            ?? payload.Select(pair => pair.Key).FirstOrDefault(key => IsInteger(payload[key])),
        CursorField.SortKind => payload.Select(pair => pair.Key).FirstOrDefault(key => key is "sort" or "sortKind" or "kind"),
        CursorField.Group => payload.Select(pair => pair.Key).FirstOrDefault(key => key is "group" or "stage" or "rank"),
        CursorField.PublicId => payload.Select(pair => pair.Key).FirstOrDefault(key => key is "id" or "publicId" or "pid"),
        _ => null,
    };

    private static bool IsInteger(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<int>(out _);

    private static bool IsSortKind(string text) =>
        text is "NAME" or "SIZE" or "UPDATED_AT" or "RELEVANCE"
            or "Name" or "Size" or "UpdatedAt" or "Relevance";
}
