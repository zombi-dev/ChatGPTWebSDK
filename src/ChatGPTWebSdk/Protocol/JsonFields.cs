using System.Text.Json;
using System.Text.Json.Nodes;

namespace ChatGPTWebSdk.Protocol;

internal static class JsonFields
{
    public static string? Text(this JsonNode? node, string field) =>
        node is JsonObject obj && obj[field] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    public static string Required(this JsonNode? node, string field) =>
        node.Text(field) is { Length: > 0 } value ? value : throw Invalid();

    public static T? Number<T>(this JsonNode? node, string field) where T : struct
    {
        if (node is not JsonObject obj || obj[field] is not JsonValue value) return null;
        if (value.TryGetValue<T>(out var number)) return number;
        // JsonValue.Create(int) keeps its CLR type, unlike a parsed JsonElement.
        if (value.TryGetValue<int>(out var small)) return Widen<T>(small);
        return value.TryGetValue<long>(out var whole) ? Widen<T>(whole) : null;
    }

    private static T? Widen<T>(long number) where T : struct
    {
        if (typeof(T) == typeof(long)) return (T)(object)number;
        if (typeof(T) == typeof(double)) return (T)(object)(double)number;
        if (typeof(T) == typeof(decimal)) return (T)(object)(decimal)number;
        return null;
    }

    public static JsonArray Rows(this JsonNode? node, string field) =>
        node is JsonObject obj && obj[field] is JsonArray array ? array : throw Invalid();

    public static JsonObject Parse(string json)
    {
        try { return JsonNode.Parse(json) as JsonObject ?? throw Invalid(); }
        catch (JsonException) { throw Invalid(); }
    }

    public static SdkException Invalid() => new("The service returned an unexpected response shape.", "invalid_protocol_response");
    public static string Identifier(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 256 || id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '~')))
            throw new ArgumentException("Invalid resource identifier.");
        return id;
    }
}
