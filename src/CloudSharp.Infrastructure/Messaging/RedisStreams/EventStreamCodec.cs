using System.Text.Json;
using System.Text.Json.Serialization;
using CloudSharp.Core.Messaging;
using StackExchange.Redis;

namespace CloudSharp.Infrastructure.Messaging.RedisStreams;

public static class EventStreamCodec
{
    public const string Stream = "cloudsharp:events";
    public const string Field = "event";

    internal static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string Encode(StreamEvent message)
    {
        if (!EventCatalog.Routes.TryGetValue(message.EventType, out var route)
            || !EventCatalog.IsValid(message, route))
        {
            throw new InvalidDataException("Invalid public event.");
        }
        return JsonSerializer.Serialize(message, Options);
    }

    internal static StreamEvent? Decode(JsonElement root)
    {
        try { return root.Deserialize<StreamEvent>(Options); }
        catch (JsonException) { return null; }
    }

    internal static StreamEvent? Decode(StreamEntry entry)
    {
        var raw = entry[Field];
        if (raw.IsNullOrEmpty)
        {
            return null;
        }
        try
        {
            return JsonSerializer.Deserialize<StreamEvent>(raw.ToString(), Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
