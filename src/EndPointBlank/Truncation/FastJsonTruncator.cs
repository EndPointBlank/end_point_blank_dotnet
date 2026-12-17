using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace EndPointBlank.Truncation;

/// <summary>
/// Prunes a JSON value so a single pathological body cannot blow the payload budget: depth 5, 20 keys
/// per object, 20 items per list, 200 bytes per string, then an overall byte budget.
/// </summary>
public static class FastJsonTruncator
{
    /// <summary>The default overall byte budget.</summary>
    public const int MaxBytes = 10_000;

    internal const int MaxDepth = 5;
    internal const int MaxList = 20;
    internal const int MaxString = 200;
    internal const int MaxKeys = 20;

    private static readonly JsonSerializerOptions Readable = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Prunes <paramref name="data"/> and serializes it, bounded by <paramref name="limit"/> bytes.</summary>
    /// <param name="data">The value.</param>
    /// <param name="limit">The overall byte budget.</param>
    /// <returns>The JSON text.</returns>
    public static string Truncate(JsonNode? data, int limit = MaxBytes)
    {
        var pruned = Prune(data, 0);
        var json = pruned?.ToJsonString(Readable) ?? "null";
        return EnsureLimit(json, limit);
    }

    /// <summary>Parses <paramref name="json"/> and truncates it; text that is not JSON is bounded as a plain string.</summary>
    /// <param name="json">The JSON text.</param>
    /// <param name="limit">The overall byte budget.</param>
    /// <returns>The JSON text.</returns>
    public static string Truncate(string? json, int limit = MaxBytes)
    {
        if (string.IsNullOrEmpty(json))
        {
            return string.Empty;
        }

        try
        {
            return Truncate(JsonNode.Parse(json), limit);
        }
        catch (JsonException)
        {
            return StringTruncator.Truncate(json, limit);
        }
    }

    private static JsonNode? Prune(JsonNode? value, int depth)
    {
        if (depth > MaxDepth)
        {
            return JsonValue.Create("[truncated]");
        }

        switch (value)
        {
            case JsonObject obj:
                var result = new JsonObject();
                foreach (var (k, v) in obj.Take(MaxKeys))
                {
                    result[k] = Prune(v, depth + 1);
                }

                return result;
            case JsonArray arr:
                return new JsonArray(arr.Take(MaxList).Select(v => Prune(v, depth + 1)).ToArray());
            case JsonValue v when v.TryGetValue<string>(out var s):
                return Encoding.UTF8.GetByteCount(s) > MaxString
                    ? JsonValue.Create(StringTruncator.Utf8Prefix(s, MaxString) + "...")
                    : JsonValue.Create(s);
            default:
                return value?.DeepClone();
        }
    }

    private static string EnsureLimit(string json, int limit)
    {
        if (Encoding.UTF8.GetByteCount(json) <= limit)
        {
            return json;
        }

        return StringTruncator.Utf8Prefix(json, Math.Max(0, limit - 20)) + "...,\"truncated\":true}";
    }
}
