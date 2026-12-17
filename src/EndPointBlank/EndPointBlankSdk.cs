namespace EndPointBlank;

/// <summary>
/// The process-wide entry point for code that does not use dependency injection:
/// <see cref="Configure"/> once at startup, then use <see cref="Current"/>.
/// </summary>
public static class EndPointBlankSdk
{
    /// <summary>This library's version, sent as <c>x-epb-sdk: dotnet/&lt;version&gt;</c> and <c>lib_version</c>.</summary>
    public const string Version = "0.1.0";

    private static readonly Lazy<EndPointBlankRuntime> Default = new(() => new EndPointBlankRuntime(new EndPointBlankOptions()));

    /// <summary>The process-wide runtime, created on first use with <c>ENDPOINTBLANK_*</c> environment fallbacks.</summary>
    public static EndPointBlankRuntime Current => Default.Value;

    /// <summary>
    /// Changes the process-wide settings. Only what <paramref name="configure"/> sets changes; a setter that
    /// throws (a negative <c>CacheTtl</c>, a base URL ending in <c>/api</c>) applies nothing from the call.
    /// </summary>
    /// <param name="configure">The change.</param>
    public static void Configure(Action<EndPointBlankOptions> configure) => Current.Configure(configure);
}
