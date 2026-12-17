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

    /// <summary>What a document that cannot fit the budget in any pruned form is reported as.</summary>
    internal const string TruncatedMarker = "{\"truncated\":true}";

    private static readonly JsonSerializerOptions Readable = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// Prunes <paramref name="data"/> and serializes it, bounded by <paramref name="limit"/> bytes. The answer is
    /// always valid JSON: a document still over budget after the default pruning is pruned again with tighter
    /// caps, and one that cannot fit at all becomes <c>{"truncated":true}</c>.
    /// </summary>
    /// <param name="data">The value.</param>
    /// <param name="limit">The overall byte budget.</param>
    /// <returns>The JSON text.</returns>
    public static string Truncate(JsonNode? data, int limit = MaxBytes)
    {
        var caps = new Caps(MaxDepth, MaxKeys, MaxList, MaxString);
        while (true)
        {
            var json = Prune(data, 0, caps)?.ToJsonString(Readable) ?? "null";
            if (Encoding.UTF8.GetByteCount(json) <= limit)
            {
                return json;
            }

            if (caps.IsTightest)
            {
                return Fallback(limit);
            }

            caps = caps.Tighter();
        }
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

    private static JsonNode? Prune(JsonNode? value, int depth, Caps caps)
    {
        if (depth > caps.Depth)
        {
            return JsonValue.Create("[truncated]");
        }

        switch (value)
        {
            case JsonObject obj:
                var result = new JsonObject();
                foreach (var (k, v) in obj.Take(caps.Keys))
                {
                    result[k] = Prune(v, depth + 1, caps);
                }

                return result;
            case JsonArray arr:
                return new JsonArray(arr.Take(caps.List).Select(v => Prune(v, depth + 1, caps)).ToArray());
            case JsonValue v when v.TryGetValue<string>(out var s):
                return Encoding.UTF8.GetByteCount(s) > caps.String
                    ? JsonValue.Create(StringTruncator.Utf8Prefix(s, caps.String) + "...")
                    : JsonValue.Create(s);
            default:
                return value?.DeepClone();
        }
    }

    private static string Fallback(int limit)
    {
        foreach (var candidate in new[] { TruncatedMarker, "null" })
        {
            if (Encoding.UTF8.GetByteCount(candidate) <= limit)
            {
                return candidate;
            }
        }

        return string.Empty;
    }

    /// <summary>The pruning caps; each tightening halves them until nothing more can be cut.</summary>
    private readonly record struct Caps(int Depth, int Keys, int List, int String)
    {
        public bool IsTightest => Depth == 0 && Keys == 1 && List == 1 && String == 0;

        public Caps Tighter() => new(Math.Max(0, Depth - 1), Math.Max(1, Keys / 2), Math.Max(1, List / 2), String / 2);
    }
}
