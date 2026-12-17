using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace EndPointBlank.Masking;

/// <summary>A parsed JSONPath step.</summary>
internal abstract record PathToken
{
    internal sealed record Child(string Name) : PathToken;

    internal sealed record Index(int Position) : PathToken;

    internal sealed record Wildcard : PathToken;

    internal sealed record Descendant(string Name) : PathToken;
}

/// <summary>
/// The client-side masking engine shared by every EndPointBlank SDK. It never throws: an uncompilable
/// regex, a blank, malformed or unsupported path, a non-JSON body, or a missing or null field all
/// degrade to a no-op.
/// </summary>
public static class MaskingEngine
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);

    // Re-serialized bodies keep <, >, &, ', + and non-ASCII text readable instead of \uXXXX escapes.
    private static readonly JsonSerializerOptions Readable = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly Regex NameRe = new(@"\G[A-Za-z0-9_]+", RegexOptions.CultureInvariant);
    private static readonly Regex IndexRe = new(@"\G(\d+)\]", RegexOptions.CultureInvariant);

    private static readonly Dictionary<string, Dictionary<string, string>> FieldMap = new(StringComparer.Ordinal)
    {
        ["request"] = new(StringComparer.Ordinal)
        {
            [MaskingTargets.RequestBody] = "request",
            [MaskingTargets.RequestHeaders] = "headers",
            [MaskingTargets.Path] = "path",
        },
        ["response"] = new(StringComparer.Ordinal) { [MaskingTargets.ResponseBody] = "body" },
        ["error"] = new(StringComparer.Ordinal) { [MaskingTargets.ErrorMessage] = "message" },
        ["log"] = new(StringComparer.Ordinal),
    };

    /// <summary>
    /// Applies <paramref name="rules"/> to a wire payload of <paramref name="recordType"/> (<c>request</c>,
    /// <c>response</c>, <c>error</c> or <c>log</c>), then <paramref name="hook"/>, whose answer is returned.
    /// The payload passed in is not modified.
    /// </summary>
    /// <param name="payload">The wire payload.</param>
    /// <param name="recordType">The record type.</param>
    /// <param name="rules">The rules, in order.</param>
    /// <param name="hook">An optional hook run last.</param>
    /// <returns>The masked payload.</returns>
    public static JsonObject Apply(JsonObject payload, string recordType, IEnumerable<MaskingRule?>? rules, Func<JsonObject, string, JsonObject>? hook)
    {
        var masked = (JsonObject)payload.DeepClone();
        foreach (var rule in rules ?? Array.Empty<MaskingRule>())
        {
            if (rule is null || !rule.Enabled)
            {
                continue;
            }

            ApplyRule(masked, recordType, rule);
        }

        return hook is null ? masked : hook(masked, recordType);
    }

    /// <summary>
    /// Why <paramref name="rule"/> can never mask anything (an unsupported path or a pattern .NET cannot compile,
    /// such as Python's <c>(?P&lt;name&gt;...)</c>), or <c>null</c> when it is usable. Such a rule is a no-op.
    /// </summary>
    internal static string? Problem(MaskingRule rule)
    {
        if (!string.IsNullOrEmpty(rule.Path) && ParsePath(rule.Path) is null)
        {
            return $"path '{rule.Path}' is not in the supported JSONPath subset";
        }

        if (!string.IsNullOrEmpty(rule.Regex))
        {
            try
            {
                _ = new Regex(rule.Regex, RegexOptions.CultureInvariant, RegexTimeout);
            }
            catch (ArgumentException ex)
            {
                return $"regex '{rule.Regex}' is not a valid .NET regular expression ({ex.Message})";
            }
        }

        return null;
    }

    /// <summary>Parses the supported JSONPath subset; <c>null</c> for blank, unsupported or garbled input.</summary>
    internal static List<PathToken>? ParsePath(string? path)
    {
        if (string.IsNullOrEmpty(path) || path[0] != '$')
        {
            return null;
        }

        var tokens = new List<PathToken>();
        var i = 1;
        while (i < path.Length)
        {
            if (string.CompareOrdinal(path, i, "..", 0, 2) == 0)
            {
                var m = NameRe.Match(path, i + 2);
                if (!m.Success)
                {
                    return null;
                }

                tokens.Add(new PathToken.Descendant(m.Value));
                i += 2 + m.Length;
            }
            else if (string.CompareOrdinal(path, i, ".*", 0, 2) == 0)
            {
                tokens.Add(new PathToken.Wildcard());
                i += 2;
            }
            else if (path[i] == '.')
            {
                var m = NameRe.Match(path, i + 1);
                if (!m.Success)
                {
                    return null;
                }

                tokens.Add(new PathToken.Child(m.Value));
                i += 1 + m.Length;
            }
            else if (path[i] == '[')
            {
                var rest = i + 1;
                if (string.CompareOrdinal(path, rest, "*]", 0, 2) == 0)
                {
                    tokens.Add(new PathToken.Wildcard());
                    i = rest + 2;
                }
                else if (rest < path.Length && (path[rest] == '\'' || path[rest] == '"'))
                {
                    var closing = path[rest] + "]";
                    var end = path.IndexOf(closing, rest + 1, StringComparison.Ordinal);
                    if (end < 0)
                    {
                        return null;
                    }

                    tokens.Add(new PathToken.Child(path[(rest + 1)..end]));
                    i = end + 2;
                }
                else
                {
                    var m = IndexRe.Match(path, rest);
                    if (!m.Success || !int.TryParse(m.Groups[1].Value, out var index))
                    {
                        return null;
                    }

                    tokens.Add(new PathToken.Index(index));
                    i = rest + m.Length;
                }
            }
            else
            {
                return null;
            }
        }

        return tokens;
    }

    /// <summary>
    /// Walks <paramref name="value"/> along <paramref name="tokens"/>, replacing each fully matched location
    /// with <paramref name="fn"/>(old value), rebuilding parents rather than mutating them.
    /// </summary>
    internal static JsonNode? Transform(JsonNode? value, IReadOnlyList<PathToken>? tokens, Func<JsonNode?, JsonNode?> fn, int start = 0)
    {
        if (tokens is null)
        {
            return Clone(value);
        }

        if (start >= tokens.Count)
        {
            return fn(Clone(value));
        }

        switch (tokens[start])
        {
            case PathToken.Child child:
                if (value is JsonObject obj && obj.ContainsKey(child.Name))
                {
                    return Rebuild(obj, (k, v) => k == child.Name ? Transform(v, tokens, fn, start + 1) : Clone(v));
                }

                return Clone(value);
            case PathToken.Index index:
                if (value is JsonArray arr && index.Position >= 0 && index.Position < arr.Count)
                {
                    var outArr = new JsonArray();
                    for (var i = 0; i < arr.Count; i++)
                    {
                        outArr.Add(i == index.Position ? Transform(arr[i], tokens, fn, start + 1) : Clone(arr[i]));
                    }

                    return outArr;
                }

                return Clone(value);
            case PathToken.Wildcard:
                return value switch
                {
                    JsonObject o => Rebuild(o, (_, v) => Transform(v, tokens, fn, start + 1)),
                    JsonArray a => new JsonArray(a.Select(v => Transform(v, tokens, fn, start + 1)).ToArray()),
                    _ => Clone(value),
                };
            case PathToken.Descendant descendant:
                return Descend(value, descendant.Name, tokens, start + 1, fn);
            default:
                return Clone(value);
        }
    }

    private static JsonNode? Descend(JsonNode? value, string key, IReadOnlyList<PathToken> tokens, int rest, Func<JsonNode?, JsonNode?> fn)
    {
        switch (value)
        {
            case JsonObject obj:
                return Rebuild(obj, (k, v) =>
                {
                    var descended = Descend(v, key, tokens, rest, fn);
                    return k == key ? Transform(descended, tokens, fn, rest) : descended;
                });
            case JsonArray arr:
                return new JsonArray(arr.Select(v => Descend(v, key, tokens, rest, fn)).ToArray());
            default:
                return Clone(value);
        }
    }

    private static JsonObject Rebuild(JsonObject source, Func<string, JsonNode?, JsonNode?> map)
    {
        var result = new JsonObject();
        foreach (var (k, v) in source)
        {
            result[k] = map(k, v);
        }

        return result;
    }

    private static JsonNode? Clone(JsonNode? node) => node?.DeepClone();

    /// <summary>
    /// Expands a replacement template for one match: <c>$$</c> is a literal <c>$</c>, <c>$&lt;digits&gt;</c> is
    /// that group or <c>""</c> (the whole digit run is one number), and any other <c>$</c> is literal.
    /// </summary>
    internal static string Expand(string template, IReadOnlyList<string> groups)
    {
        var output = new StringBuilder();
        var i = 0;
        while (i < template.Length)
        {
            var ch = template[i];
            if (ch != '$')
            {
                output.Append(ch);
                i++;
                continue;
            }

            var next = i + 1 < template.Length ? template[i + 1] : '\0';
            if (next == '$')
            {
                output.Append('$');
                i += 2;
                continue;
            }

            if (char.IsAsciiDigit(next))
            {
                var j = i + 1;
                while (j < template.Length && char.IsAsciiDigit(template[j]))
                {
                    j++;
                }

                if (int.TryParse(template.AsSpan(i + 1, j - i - 1), out var n) && n < groups.Count)
                {
                    output.Append(groups[n]);
                }

                i = j;
                continue;
            }

            output.Append('$');
            i++;
        }

        return output.ToString();
    }

    /// <summary>Replaces every non-overlapping match using <see cref="Expand"/>; zero-width matches cannot loop.</summary>
    internal static string RegexReplaceAll(Regex pattern, string input, string template)
    {
        var output = new StringBuilder();
        var last = 0;
        var pos = 0;
        while (pos <= input.Length)
        {
            var m = pattern.Match(input, pos);
            if (!m.Success)
            {
                break;
            }

            var start = m.Index;
            var end = m.Index + m.Length;
            output.Append(input, last, start - last);
            var groups = new List<string>(m.Groups.Count);
            for (var g = 0; g < m.Groups.Count; g++)
            {
                groups.Add(m.Groups[g].Success ? m.Groups[g].Value : string.Empty);
            }

            output.Append(Expand(template, groups));
            last = end;
            if (end == start)
            {
                if (start < input.Length)
                {
                    output.Append(input[start]);
                }

                last = start + 1;
                pos = start + 1;
            }
            else
            {
                pos = end;
            }
        }

        if (last < input.Length)
        {
            output.Append(input, last, input.Length - last);
        }

        return output.ToString();
    }

    private static void ApplyRule(JsonObject payload, string recordType, MaskingRule rule)
    {
        if (!FieldMap.TryGetValue(recordType, out var fields) || rule.Target is null || !fields.TryGetValue(rule.Target, out var key))
        {
            return;
        }

        if (!payload.TryGetPropertyValue(key, out var value) || value is null)
        {
            return;
        }

        try
        {
            payload[key] = MaskField(value, rule);
        }
        catch (RegexMatchTimeoutException)
        {
            // A pathological pattern degrades to a no-op like any other unusable rule.
        }
    }

    private static JsonNode? MaskField(JsonNode value, MaskingRule rule)
    {
        var replacement = string.IsNullOrEmpty(rule.ReplacementValue) ? "..." : rule.ReplacementValue;
        var hasPath = !string.IsNullOrEmpty(rule.Path);
        var tokens = hasPath ? ParsePath(rule.Path) : null;
        var pathInvalid = hasPath && tokens is null;

        Regex? regex = null;
        if (!pathInvalid && !string.IsNullOrEmpty(rule.Regex))
        {
            try
            {
                regex = new Regex(rule.Regex, RegexOptions.CultureInvariant, RegexTimeout);
            }
            catch (ArgumentException)
            {
                regex = null;
            }
        }

        if (value is JsonValue text && text.TryGetValue<string>(out var str))
        {
            if (rule.Target is MaskingTargets.RequestBody or MaskingTargets.ResponseBody)
            {
                JsonNode? decoded;
                try
                {
                    decoded = JsonNode.Parse(str);
                }
                catch (JsonException)
                {
                    return ApplyToRawString(str, regex, replacement);
                }

                var masked = ApplyToValue(decoded, tokens, regex, replacement);
                return JsonValue.Create(masked?.ToJsonString(Readable) ?? "null");
            }

            return ApplyToRawString(str, regex, replacement);
        }

        if (value is JsonObject)
        {
            return ApplyToValue(value, tokens, regex, replacement);
        }

        return value.DeepClone();
    }

    private static JsonNode ApplyToRawString(string value, Regex? regex, string replacement) =>
        JsonValue.Create(regex is null ? value : RegexReplaceAll(regex, value, replacement));

    private static JsonNode? ApplyToValue(JsonNode? value, List<PathToken>? tokens, Regex? regex, string replacement)
    {
        if (tokens is not null && regex is not null)
        {
            return Transform(value, tokens, old => RegexReplaceLeaves(old, regex, replacement));
        }

        if (tokens is not null)
        {
            return Transform(value, tokens, _ => JsonValue.Create(replacement));
        }

        if (regex is not null)
        {
            return RegexReplaceLeaves(value, regex, replacement);
        }

        return Clone(value);
    }

    internal static JsonNode? RegexReplaceLeaves(JsonNode? node, Regex regex, string replacement) => node switch
    {
        JsonValue v when v.TryGetValue<string>(out var s) => JsonValue.Create(RegexReplaceAll(regex, s, replacement)),
        JsonArray a => new JsonArray(a.Select(x => RegexReplaceLeaves(x, regex, replacement)).ToArray()),
        JsonObject o => Rebuild(o, (_, v) => RegexReplaceLeaves(v, regex, replacement)),
        _ => Clone(node),
    };
}
