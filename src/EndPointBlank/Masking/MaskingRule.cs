namespace EndPointBlank.Masking;

/// <summary>
/// One client-side masking rule. It targets one field and masks by a JSONPath, a regex, or both: with
/// only a path the selected node is replaced; with only a regex every match is replaced; with both the
/// regex applies only within the selected nodes.
/// </summary>
public sealed record MaskingRule
{
    /// <summary>
    /// Exactly one of <see cref="MaskingTargets.RequestBody"/>, <see cref="MaskingTargets.RequestHeaders"/>,
    /// <see cref="MaskingTargets.Path"/>, <see cref="MaskingTargets.ResponseBody"/> or <see cref="MaskingTargets.ErrorMessage"/>.
    /// </summary>
    public required string Target { get; init; }

    /// <summary>
    /// An optional JSONPath (supported subset: <c>$</c>, <c>.name</c>, <c>['name']</c>, <c>[n]</c>,
    /// <c>.*</c>/<c>[*]</c> and <c>..name</c>). Keys are case-sensitive.
    /// </summary>
    public string? Path { get; init; }

    /// <summary>An optional regular expression.</summary>
    public string? Regex { get; init; }

    /// <summary>
    /// The replacement (default <c>"..."</c>). With a regex it supports <c>$1</c>, <c>$2</c>, … (<c>$0</c> the
    /// whole match, <c>$$</c> a literal <c>$</c>; a missing group expands to <c>""</c>).
    /// </summary>
    public string? ReplacementValue { get; init; }

    /// <summary>Set <c>false</c> to keep a rule defined but skip it.</summary>
    public bool Enabled { get; init; } = true;
}

/// <summary>The masking targets.</summary>
public static class MaskingTargets
{
    /// <summary>The request body (<c>request</c> on the wire).</summary>
    public const string RequestBody = "request_body";

    /// <summary>The request headers (<c>headers</c> on the wire).</summary>
    public const string RequestHeaders = "request_headers";

    /// <summary>The request path (<c>path</c> on the wire).</summary>
    public const string Path = "path";

    /// <summary>The response body (<c>body</c> on the wire).</summary>
    public const string ResponseBody = "response_body";

    /// <summary>An error's message (<c>message</c> on the wire).</summary>
    public const string ErrorMessage = "error_message";
}
